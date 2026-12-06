use std::sync::Arc;

use super::{BotFsm, DailyState, ROLE_CLONE, ROLE_GOLD, ROLE_QUEST};
use crate::bot::mob_db::{is_gold_item, QuestKind};
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::text::fold_vi;
use crate::world::graph::MapGraph;
use crate::world::shared::{SharedWorld, SkillMeta};
use crate::world::xmap::teleport_to;

const BASIC_ATTACK_SKILLS: [i8; 8] = [0, 2, 4, 1, 3, 5, 9, 17];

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

    pub(super) fn should_eat_bean(is_self_drop_gold: bool, hp_pct: i32, mp_pct: i32, bean_pct: i32) -> bool {
        let pct = if bean_pct > 0 { bean_pct } else { 20 };
        if is_self_drop_gold {
            return mp_pct <= 5;
        }
        hp_pct <= pct || mp_pct <= pct
    }

    pub(super) fn should_snap_floor(target_y: i16, floor_y: i16, _range_y: i16) -> bool {
        floor_y > 0 && (floor_y - target_y).abs() <= 24
    }

    pub(super) fn consume_bean(&mut self, st: &SessionState, world: &Arc<SharedWorld>, now_ms: i64, is_self_drop_gold: bool, out: &mut Vec<Packet>) {
        if st.is_die || now_ms - self.bean_at < 10_000 {
            return;
        }
        if Self::should_eat_bean(is_self_drop_gold, st.hp_percent(), st.mp_percent(), self.profile.daily_bean_pct) {
            if let Some(tid) = st.find_bean_template_id(world) {
                self.bean_at = now_ms;
                out.push(tx::use_item(0, 1, -1, tid));
            }
        }
    }

    pub(super) fn perform_self_drop_hit(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, now_ms: i64, why: &str, out: &mut Vec<Packet>) {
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
        let Some(sk) = self.pick_ready_skill(st, world, now_ms) else {
            return;
        };
        let tpl = sk.template_id as i16;
        if st.selected_skill_tpl != tpl {
            st.selected_skill_tpl = tpl;
            out.push(tx::select_skill(tpl));
        }
        st.skill_last_use_ms.insert(sk.skill_id, now_ms);
        self.hit_at = now_ms;
        self.pending_hit = true;
        self.hit_hp = st.hp;
        if self.gold_at_hit < 0 {
            self.gold_at_hit = st.xu;
        }
        out.push(tx::attack_char(st.char_id, 1));
        let self_name = st.char_name.clone();
        self.record_hit(st, now_ms, &self_name, &sk.name);
        self.set_state("QUEST", &format!("Nhả vàng ({}, lượt {})", why, self.deaths));
    }

    pub(super) fn attack_mob(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, m: &crate::state::MobState, now_ms: i64, out: &mut Vec<Packet>) {
        let sk_opt = self.pick_ready_skill(st, world, now_ms);
        let (rx, ry) = sk_opt
            .as_ref()
            .map(|s| ((s.dx - 8).clamp(32, 96), (s.dy - 8).clamp(32, 72)))
            .unwrap_or((48, 48));
        if (st.cx - m.x).abs() > rx || (st.cy - m.y).abs() > ry {
            if now_ms - self.move_at > 110 {
                self.move_at = now_ms;
                let floor_y = st
                    .map_grid
                    .as_ref()
                    .map(|g| g.find_floor_y(&st.tile_types, m.x, m.y))
                    .unwrap_or(m.y);
                let snap = Self::should_snap_floor(m.y, floor_y, ry);
                teleport_to(st, m.x, m.y, snap, out);
            }
            if (st.cx - m.x).abs() > rx || (st.cy - m.y).abs() > ry {
                return;
            }
        }
        let Some(sk) = sk_opt else {
            return;
        };
        if now_ms - self.hit_at < 180 {
            return;
        }
        if self.mob_track_id == Some(m.mob_id) {
            if m.hp < self.mob_track_hp {
                self.mob_track_hp = m.hp;
                self.mob_stale_hits = 0;
            } else {
                self.mob_stale_hits = self.mob_stale_hits.saturating_add(1);
                if self.mob_stale_hits == 4 {
                    st.selected_skill_tpl = -1;
                    teleport_to(st, m.x, m.y, false, out);
                } else if self.mob_stale_hits >= 10 {
                    self.mob_ignore_until.insert(m.mob_id, now_ms + 8000);
                    self.mob_track_id = None;
                    self.mob_stale_hits = 0;
                    self.log_daily(format!(
                        "COMBAT_SKIP mob={} ({},{}) me=({},{}) hp={} sk={}(dx={})",
                        m.mob_id, m.x, m.y, st.cx, st.cy, m.hp, sk.template_id, sk.dx
                    ));
                    return;
                }
            }
        } else {
            self.mob_track_id = Some(m.mob_id);
            self.mob_track_hp = m.hp;
            self.mob_stale_hits = 0;
        }
        let tpl = sk.template_id as i16;
        if st.selected_skill_tpl != tpl {
            st.selected_skill_tpl = tpl;
            out.push(tx::select_skill(tpl));
        }
        st.skill_last_use_ms.insert(sk.skill_id, now_ms);
        self.hit_at = now_ms;
        let dir = if m.x >= st.cx { 1 } else { -1 };
        out.push(tx::attack_mob(m.mob_id, dir));
        let mob_name = world.mob_name(m.template_id);
        let target_label = if mob_name.is_empty() { self.q_mob_name.clone() } else { mob_name };
        self.record_hit(st, now_ms, &target_label, &sk.name);
    }

    pub(super) fn attack_char(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, cid: i32, cname: &str, tx_x: i16, tx_y: i16, now_ms: i64, out: &mut Vec<Packet>) {
        let sk_opt = self.pick_ready_skill(st, world, now_ms);
        let (rx, ry) = sk_opt
            .as_ref()
            .map(|s| ((s.dx * 3 / 2).max(70), (s.dy + 30).max(70)))
            .unwrap_or((85, 85));
        if (st.cx - tx_x).abs() > rx || (st.cy - tx_y).abs() > ry {
            if now_ms - self.move_at > 65 {
                self.move_at = now_ms;
                let floor_y = st
                    .map_grid
                    .as_ref()
                    .map(|g| g.find_floor_y(&st.tile_types, tx_x, tx_y))
                    .unwrap_or(tx_y);
                let snap = Self::should_snap_floor(tx_y, floor_y, ry);
                teleport_to(st, tx_x, tx_y, snap, out);
            }
            if (st.cx - tx_x).abs() > rx || (st.cy - tx_y).abs() > ry {
                return;
            }
        }
        let Some(sk) = sk_opt else {
            return;
        };
        if now_ms - self.hit_at < 220 {
            return;
        }
        let tpl = sk.template_id as i16;
        if st.selected_skill_tpl != tpl {
            st.selected_skill_tpl = tpl;
            out.push(tx::select_skill(tpl));
        }
        st.skill_last_use_ms.insert(sk.skill_id, now_ms);
        self.hit_at = now_ms;
        let dir = if tx_x >= st.cx { 1 } else { -1 };
        out.push(tx::attack_char(cid, dir));
        self.record_hit(st, now_ms, cname, &sk.name);
    }

    fn pick_ready_skill(&self, st: &SessionState, world: &Arc<SharedWorld>, now_ms: i64) -> Option<SkillMeta> {
        let meta = world.meta.read().ok()?;
        if meta.skills.is_empty() {
            let tpl = (st.gender.clamp(0, 2) * 2) as i8;
            return Some(SkillMeta {
                skill_id: tpl as i16,
                template_id: tpl,
                name: "Basic".into(),
                skill_type: 1,
                mana_use_type: 0,
                mana_use: 0,
                cooldown_ms: 350,
                dx: 75,
                dy: 75,
                damage: 0,
            });
        }
        let is_ready = |sk: &SkillMeta| -> bool {
            let need_mp = if sk.mana_use_type == 1 {
                st.mp_max * (sk.mana_use as i64) / 100
            } else {
                sk.mana_use as i64
            };
            if st.mp < need_mp {
                return false;
            }
            let last = st.skill_last_use_ms.get(&sk.skill_id).copied().unwrap_or(i64::MIN / 2);
            let cd = (sk.cooldown_ms as i64).max(180);
            now_ms - last >= cd
        };
        for &want_tpl in &BASIC_ATTACK_SKILLS {
            for &sid in &st.skill_ids {
                if let Some(sk) = meta.skills.get(&sid) {
                    if sk.template_id == want_tpl && is_ready(sk) {
                        return Some(sk.clone());
                    }
                }
            }
        }
        for &sid in &st.skill_ids {
            if let Some(sk) = meta.skills.get(&sid) {
                if matches!(sk.template_id, 6 | 7 | 8 | 12 | 13 | 14 | 19 | 20 | 21 | 22 | 23) {
                    continue;
                }
                if sk.skill_type != 2 && sk.skill_type != 3 && sk.skill_type != 4 && is_ready(sk) {
                    return Some(sk.clone());
                }
            }
        }
        None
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
        if (st.cx - it.x).abs() > 48 || (st.cy - it.y).abs() > 48 {
            if now_ms - self.move_at > 65 {
                self.move_at = now_ms;
                teleport_to(st, it.x, it.y, true, out);
            }
            if (st.cx - it.x).abs() > 48 || (st.cy - it.y).abs() > 48 {
                return true;
            }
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
        self.xu_at_pick = st.xu;
        self.xu_pick_watch_at = now_ms;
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
            if now_ms - self.spot_arrive < 500 {
                return false;
            }
            if self.zone_tries >= 4 && now_ms - self.zone_try_at > 12_000 {
                self.zone_give_up = true;
                return false;
            }
            if now_ms - self.zone_try_at >= 2500 {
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

#[cfg(test)]
mod tests {
    use super::*;
    use crate::bot::profile::FarmProfile;

    #[test]
    fn pick_ready_skill_resolves_skill_id_to_template_id() {
        let world = Arc::new(SharedWorld {
            assets_res_dir: std::path::PathBuf::new(),
            info_blob: Vec::new(),
            tile_sets: std::sync::RwLock::new(Default::default()),
            map_grids: std::sync::RwLock::new(Default::default()),
            meta: std::sync::RwLock::new(Default::default()),
        });
        {
            let mut m = world.meta.write().unwrap();
            m.skills.insert(114, SkillMeta {
                skill_id: 114,
                template_id: 4,
                name: "Đấm Galick".into(),
                skill_type: 1,
                mana_use_type: 0,
                mana_use: 10,
                cooldown_ms: 400,
                dx: 80,
                dy: 80,
                damage: 200,
            });
        }
        let mut st = SessionState::default();
        st.gender = 2;
        st.mp = 500;
        st.mp_max = 1000;
        st.skill_ids = vec![114];
        let fsm = BotFsm::new(FarmProfile::default());
        let sk = fsm.pick_ready_skill(&st, &world, 1000).expect("must pick Galick");
        assert_eq!(sk.template_id, 4);
        assert_eq!(sk.skill_id, 114);
        assert!(BotFsm::should_snap_floor(336, 336, 85));
        assert!(!BotFsm::should_snap_floor(140, 336, 85));
        assert!(BotFsm::should_eat_bean(false, 15, 80, 20));
        assert!(!BotFsm::should_eat_bean(true, 15, 80, 20));
        assert!(BotFsm::should_eat_bean(true, 15, 3, 20));
    }
}
