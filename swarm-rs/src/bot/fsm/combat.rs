use std::sync::Arc;

use super::{BotFsm, DailyState, ROLE_CLONE, ROLE_GOLD, ROLE_QUEST};
use crate::bot::mob_db::{is_gold_item, QuestKind};
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::text::fold_vi;
use crate::world::graph::MapGraph;
use crate::world::shared::SharedWorld;

const BASIC_ATTACK_SKILLS: [i16; 8] = [0, 2, 4, 1, 3, 5, 9, 17];

impl BotFsm {
    pub(super) fn handle_death(&mut self, st: &SessionState, now_ms: i64, out: &mut Vec<Packet>) -> bool {
        let dead = st.is_die || st.hp <= 0;
        if !dead {
            if self.dead_at != 0 {
                self.on_revived(st, now_ms);
            }
            self.dead_at = 0;
            return false;
        }
        if self.dead_at == 0 {
            self.dead_at = now_ms;
            self.revive_at = 0;
            self.deaths += 1;
            self.pending_hit = false;
            self.no_dmg_hits = 0;
            self.alive_at = 0;
            if self.role == ROLE_QUEST && self.state == DailyState::DoQuest && self.quest_kind == QuestKind::Gold && !self.farm_gold && self.profile.daily_gold_way == 0 && self.is_low_gold(st) {
                self.farm_gold = true;
                self.setup_gold_farm(st);
            }
        }
        let wait_ms = (self.profile.daily_dead_wait_sec.clamp(1, 60) as i64) * 1000;
        if now_ms - self.dead_at < wait_ms {
            self.set_state("DEAD", "Chờ hồi sinh...");
            return true;
        }
        if self.revive_at != 0 && now_ms - self.revive_at < 15_000 {
            return true;
        }
        self.revive_at = now_ms;
        if self.profile.daily_revive_mode == 1 {
            out.push(tx::wake_up_from_dead());
        } else {
            out.push(tx::return_town_from_dead());
        }
        self.spot_arrive = 0;
        self.zone_tries = 0;
        true
    }

    fn on_revived(&mut self, st: &SessionState, now_ms: i64) {
        self.alive_at = now_ms;
        let took = if self.revive_at > 0 { now_ms - self.revive_at } else { 0 };
        let prev = self.gold_at_hit;
        self.gold_at_hit = -1;
        if took > 12_000 {
            self.trigger_lag_rest(now_ms, "hồi sinh chậm");
        }
        let gold_role = self.role == ROLE_GOLD || (self.role == ROLE_QUEST && self.state == DailyState::DoQuest && self.quest_kind == QuestKind::Gold && !self.farm_gold);
        if prev < 50_000 || !gold_role {
            return;
        }
        if prev - st.xu > 0 {
            self.no_drop_deaths = 0;
            return;
        }
        self.no_drop_deaths += 1;
        if self.no_drop_deaths >= 2 {
            self.no_drop_servers.insert(fold_vi(&self.server_host));
            if self.role == ROLE_QUEST {
                self.farm_gold = true;
                self.setup_gold_farm(st);
            }
        }
    }

    pub(super) fn wait_after_revive(&mut self, st: &SessionState, world: &Arc<SharedWorld>, now_ms: i64, target_map: u16, out: &mut Vec<Packet>) -> bool {
        if self.alive_at == 0 {
            return false;
        }
        if now_ms - self.alive_at < 2000 {
            self.set_state("BUFF", "Chờ 2s ổn định...");
            return true;
        }
        self.alive_at = 0;
        if st.map_id != target_map && st.c_flag == 8 && self.role != ROLE_CLONE && self.profile.daily_travel_bean && st.hp_percent() < 30 {
            if let Some(tid) = st.find_bean_template_id(world) {
                out.push(tx::use_item(0, 1, -1, tid));
            }
        }
        false
    }

    pub(super) fn consume_bean(&mut self, st: &SessionState, world: &Arc<SharedWorld>, now_ms: i64, out: &mut Vec<Packet>) {
        if st.is_die || now_ms - self.bean_at < 2500 {
            return;
        }
        let pct = if self.profile.daily_bean_pct > 0 { self.profile.daily_bean_pct } else { 20 };
        if st.hp_percent() <= pct || st.mp_percent() <= pct {
            if let Some(tid) = st.find_bean_template_id(world) {
                self.bean_at = now_ms;
                out.push(tx::use_item(0, 1, -1, tid));
            }
        }
    }

    pub(super) fn perform_self_drop_hit(&mut self, st: &mut SessionState, now_ms: i64, why: &str, out: &mut Vec<Packet>) {
        if !self.ensure_black_flag(st, now_ms, out) {
            self.set_state("QUEST", &format!("Bật cờ đen ({})", why));
            return;
        }
        if now_ms - self.flag_seen_at < 1000 || now_ms - self.hit_at < 1000 {
            return;
        }
        if self.pending_hit {
            if st.hp < self.hit_hp {
                self.pending_hit = false;
                self.no_dmg_hits = 0;
            } else if now_ms - self.hit_at < 2500 {
                return;
            } else {
                self.pending_hit = false;
                self.no_dmg_hits += 1;
                if self.no_dmg_hits >= 3 {
                    self.trigger_lag_rest(now_ms, "3 đòn không tụt HP");
                    self.drop_flag(out);
                    return;
                }
            }
        }
        let skill = self.pick_skill(st);
        if st.selected_skill_tpl != skill {
            st.selected_skill_tpl = skill;
            out.push(tx::select_skill(skill));
        }
        self.hit_at = now_ms;
        self.pending_hit = true;
        self.hit_hp = st.hp;
        if self.gold_at_hit < 0 {
            self.gold_at_hit = st.xu;
        }
        out.push(tx::attack_char(st.char_id, 1));
        self.set_state("QUEST", &format!("Nhả vàng ({}, lượt {})", why, self.deaths));
    }

    pub(super) fn attack_mob(&mut self, st: &mut SessionState, m: &crate::state::MobState, now_ms: i64, out: &mut Vec<Packet>) {
        if (st.cx - m.x).abs() > 75 || (st.cy - m.y).abs() > 75 {
            if now_ms - self.move_at > 450 {
                self.move_at = now_ms;
                st.cx = m.x;
                st.cy = m.y;
                out.push(tx::char_move(false, m.x, Some(m.y)));
            }
            return;
        }
        if now_ms - self.hit_at < 350 {
            return;
        }
        let skill = self.pick_skill(st);
        if st.selected_skill_tpl != skill {
            st.selected_skill_tpl = skill;
            out.push(tx::select_skill(skill));
        }
        self.hit_at = now_ms;
        let dir = if m.x >= st.cx { 1 } else { -1 };
        out.push(tx::attack_mob(m.mob_id, dir));
    }

    pub(super) fn attack_char(&mut self, st: &mut SessionState, cid: i32, tx_x: i16, tx_y: i16, now_ms: i64, out: &mut Vec<Packet>) {
        if (st.cx - tx_x).abs() > 75 || (st.cy - tx_y).abs() > 75 {
            if now_ms - self.move_at > 450 {
                self.move_at = now_ms;
                st.cx = tx_x;
                st.cy = tx_y;
                out.push(tx::char_move(false, tx_x, Some(tx_y)));
            }
            return;
        }
        if now_ms - self.hit_at < 450 {
            return;
        }
        let skill = self.pick_skill(st);
        if st.selected_skill_tpl != skill {
            st.selected_skill_tpl = skill;
            out.push(tx::select_skill(skill));
        }
        self.hit_at = now_ms;
        let dir = if tx_x >= st.cx { 1 } else { -1 };
        out.push(tx::attack_char(cid, dir));
    }

    fn pick_skill(&self, st: &SessionState) -> i16 {
        for &id in &BASIC_ATTACK_SKILLS {
            if st.skill_ids.contains(&id) {
                return id;
            }
        }
        st.skill_ids.first().copied().unwrap_or(0)
    }

    pub(super) fn try_pick_gold(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, now_ms: i64, allow_any: bool, out: &mut Vec<Packet>) -> bool {
        let best = st.items.iter().filter(|it| {
            let itype = world.item_type(it.template_id);
            if !is_gold_item(it.template_id, itype) {
                return false;
            }
            let mine = it.player_id == st.char_id || it.player_id == -1 || it.player_id == 0;
            if !allow_any && !mine {
                return false;
            }
            if let Some(&b) = self.gold_block_at.get(&it.item_map_id) {
                if now_ms - b < if mine { 8000 } else { 2000 } {
                    return false;
                }
            }
            if let Some(&t) = self.gold_try_at.get(&it.item_map_id) {
                if now_ms - t < if mine { 900 } else { 2000 } {
                    return false;
                }
            }
            true
        }).min_by_key(|it| (st.cx - it.x).abs() + (st.cy - it.y).abs()).cloned();

        let Some(it) = best else {
            return false;
        };
        if (st.cx - it.x).abs() > 40 || (st.cy - it.y).abs() > 40 {
            if now_ms - self.move_at > 450 {
                self.move_at = now_ms;
                st.cx = it.x;
                st.cy = it.y;
                out.push(tx::char_move(false, it.x, Some(it.y)));
            }
            return true;
        }
        let tries = self.gold_try_count.entry(it.item_map_id).or_insert(0);
        *tries += 1;
        if *tries >= 5 {
            self.gold_try_count.remove(&it.item_map_id);
            self.gold_block_at.insert(it.item_map_id, now_ms);
        }
        self.gold_try_at.insert(it.item_map_id, now_ms);
        self.last_gold_item = it.item_map_id;
        self.last_gold_at = now_ms;
        self.gold_picks += 1;
        out.push(tx::pick_item(it.item_map_id));
        true
    }

    pub(super) fn move_to_spot(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, graph: &Arc<MapGraph>, map: u16, zone: i8, now_ms: i64, out: &mut Vec<Packet>) -> bool {
        if map != self.last_move_map || zone != self.last_move_zone {
            self.last_move_map = map;
            self.last_move_zone = zone;
            self.spot_arrive = if st.map_id == map { now_ms } else { 0 };
            self.zone_tries = 0;
            self.zone_give_up = false;
        }
        if st.map_id != map {
            self.nav.goto(map, st.map_id);
            out.extend(self.nav.tick(st, graph, world, now_ms));
            return false;
        }
        if self.spot_arrive == 0 {
            self.spot_arrive = now_ms;
        }
        if zone >= 0 && st.zone_id != zone && !self.zone_give_up {
            if now_ms - self.spot_arrive < 1500 {
                return false;
            }
            if self.zone_tries >= 4 && now_ms - self.zone_try_at > 15_000 {
                self.zone_give_up = true;
                return false;
            }
            if now_ms - self.zone_try_at >= 4500 {
                self.zone_tries += 1;
                self.zone_try_at = now_ms;
                out.push(tx::request_change_zone(zone));
            }
            return false;
        }
        true
    }

    pub(super) fn ensure_black_flag(&mut self, st: &SessionState, now_ms: i64, out: &mut Vec<Packet>) -> bool {
        if st.c_flag == 8 {
            if self.flag_seen_at == 0 {
                self.flag_seen_at = now_ms;
            }
            return true;
        }
        self.flag_seen_at = 0;
        if now_ms - self.flag_at > 3000 {
            self.flag_at = now_ms;
            self.used_flag = true;
            out.push(tx::get_flag(1, 8));
        }
        false
    }

    pub(super) fn drop_flag(&mut self, out: &mut Vec<Packet>) {
        if self.used_flag {
            self.used_flag = false;
            out.push(tx::get_flag(1, 0));
        }
    }

    pub(super) fn run_ki_refill(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, graph: &Arc<MapGraph>, now_ms: i64, out: &mut Vec<Packet>) -> bool {
        if st.mp_max <= 0 || st.has_bean_in_bag() {
            self.refill_going = false;
            self.refill_enter_home_at = 0;
            return false;
        }
        let home = 21 + st.gender.clamp(0, 2) as u16;
        if st.map_id == home {
            if self.refill_enter_home_at == 0 {
                self.refill_enter_home_at = now_ms;
            }
            if now_ms - self.chicken_at >= 1000 {
                self.chicken_at = now_ms;
                out.push(tx::pick_item(-1));
            }
            if st.mp_percent() >= 80 || now_ms - self.refill_enter_home_at > 6000 {
                self.refill_going = false;
                self.refill_enter_home_at = 0;
                self.refill_cooldown_until = now_ms + 60_000;
                return false;
            }
            self.set_state("BUFF", "Hồi KI tại nhà...");
            return self.refill_going;
        }
        if !self.refill_going && (now_ms < self.refill_cooldown_until || st.mp_percent() >= 5) {
            return false;
        }
        self.refill_going = true;
        self.nav.goto(home, st.map_id);
        out.extend(self.nav.tick(st, graph, world, now_ms));
        self.set_state("BUFF", "Hết KI -> về nhà");
        true
    }
}
