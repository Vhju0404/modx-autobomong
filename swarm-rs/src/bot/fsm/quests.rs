use std::sync::Arc;

use super::{BotFsm, DailyState, ROLE_CLONE, ROLE_GOLD};
use crate::bot::mob_db::{
    parse_int_list_csv, parse_zone_range_list, pick_spot_map, QuestKind,
};
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::text::fold_vi;
use crate::world::graph::MapGraph;
use crate::world::shared::SharedWorld;
use crate::world::xmap::teleport_to;

impl BotFsm {
    pub(super) fn do_current_quest(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, graph: &Arc<MapGraph>, now_ms: i64, out: &mut Vec<Packet>) {
        if self.profile.daily_max_minutes > 0 && now_ms - self.quest_at > (self.profile.daily_max_minutes as i64) * 60_000 {
            self.cancel_quest(now_ms, "quá thời gian tối đa");
            return;
        }
        match self.quest_kind {
            QuestKind::Mob => {
                let m = self.q_map;
                let tpl = self.q_mob_tpl;
                let pick = self.profile.daily_mob_pick_gold;
                self.do_mob_quest(st, world, graph, now_ms, m, tpl, pick, out);
            }
            QuestKind::Gold => self.do_gold_quest(st, world, graph, now_ms, out),
            QuestKind::Kill => self.do_kill_quest(st, world, graph, now_ms, out),
            QuestKind::Thief => self.do_thief_quest(st, world, graph, now_ms, out),
            QuestKind::None => self.state = DailyState::Idle,
        }
    }

    fn do_mob_quest(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, graph: &Arc<MapGraph>, now_ms: i64, map: u16, tpl: Option<i16>, pick_gold: bool, out: &mut Vec<Packet>) {
        if st.map_id != map {
            self.zone_checked = false;
            self.nav.goto(map, st.map_id);
            out.extend(self.nav.tick(st, graph, world, now_ms));
            self.set_state("TRAVEL", &format!("Bay tới Map {} ({})", map, self.quest_summary));
            return;
        }
        if !self.zone_checked {
            self.zone_checked = true;
            self.q_zone = -1;
            self.zone_tries = 0;
            self.spot_arrive = now_ms;
            if self.profile.daily_mob_zone_mode == 0 {
                let others = st.count_other_players();
                let has_boss = st.others.iter().any(|c| c.char_id < 0 && !c.is_die && c.hp > 0 && c.type_pk == 5);
                let has_mob_now = st.mobs.iter().any(|m| {
                    !m.is_die && m.hp > 0 && m.status != 0 && m.status != 1 && tpl.map(|t| m.template_id == t).unwrap_or(true)
                });
                let crowded = others > 2 || (st.zone_id == 0 && (others >= 1 || self.deaths >= 1));
                let empty_low = !has_mob_now && st.zone_id <= 1 && !((63..=83).contains(&map) && st.zone_id == 1);
                if has_boss || crowded || empty_low {
                    self.last_mob_zone_ask_at = now_ms;
                    self.waiting_mob_zone_switch = true;
                    out.push(tx::open_ui_zone());
                    self.set_state(
                        "ZONE",
                        if has_boss { "Có Boss -> đổi khu vắng" } else if crowded { "Khu đông -> tìm khu vắng" } else { "Hết quái -> tìm khu vắng" },
                    );
                    return;
                }
            }
        }
        if self.profile.daily_mob_zone_mode == 0
            && now_ms - self.last_mob_zone_ask_at > 5000
            && st.others.iter().any(|c| c.char_id < 0 && !c.is_die && c.hp > 0 && c.type_pk == 5)
        {
            self.last_mob_zone_ask_at = now_ms;
            self.waiting_mob_zone_switch = true;
            out.push(tx::open_ui_zone());
            self.set_state("ZONE", "Boss vừa ra -> né sang khu khác");
            return;
        }
        if pick_gold && self.try_pick_gold(st, world, now_ms, false, out) {
            return;
        }
        let target = st.mobs.iter().filter(|m| {
            !m.is_die
                && m.hp > 0
                && m.status != 0
                && m.status != 1
                && tpl.map(|t| m.template_id == t).unwrap_or(true)
                && self.mob_ignore_until.get(&m.mob_id).copied().unwrap_or(0) <= now_ms
        })
            .min_by_key(|m| (st.cx - m.x).abs() + (st.cy - m.y).abs())
            .cloned();
        if let Some(m) = target {
            self.no_mob_at = 0;
            self.attack_mob(st, world, &m, now_ms, out);
            self.set_state("QUEST", &format!("{} · K{}", self.quest_summary, st.zone_id));
        } else {
            if self.no_mob_at == 0 {
                self.no_mob_at = now_ms;
            }
            let wait_ms = if self.profile.daily_no_mob_switch_sec > 0 {
                (self.profile.daily_no_mob_switch_sec.clamp(3, 120) as i64) * 1000
            } else {
                0
            };
            if wait_ms > 0 && now_ms - self.no_mob_at > wait_ms && now_ms - self.last_mob_zone_ask_at > 5000 {
                self.no_mob_at = now_ms;
                self.last_mob_zone_ask_at = now_ms;
                self.waiting_mob_zone_switch = true;
                out.push(tx::open_ui_zone());
            }
            self.set_state("QUEST", &format!("Chờ quái {} · K{}", self.q_mob_name, st.zone_id));
        }
    }

    fn do_gold_quest(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, graph: &Arc<MapGraph>, now_ms: i64, out: &mut Vec<Packet>) {
        if self.xu_at_pick >= 0 {
            if now_ms - self.xu_pick_watch_at > 3000 {
                self.xu_at_pick = -1;
            } else if st.xu > self.xu_at_pick {
                let delta = st.xu - self.xu_at_pick;
                self.xu_at_pick = -1;
                if now_ms - self.last_server_gold_prog_at > 1500 {
                    if self.prog_need <= 0 && self.quest_need > 0 {
                        self.prog_need = self.quest_need;
                    }
                    self.prog_done = if self.prog_need > 0 {
                        self.prog_need.min(self.prog_done + delta)
                    } else {
                        self.prog_done + delta
                    };
                }
            }
        }
        if self.farm_gold {
            self.drop_flag(out);
            let m = self.q_map;
            self.do_mob_quest(st, world, graph, now_ms, m, None, true, out);
            return;
        }
        if self.profile.daily_gold_way == 1 && !self.fallback_self {
            let Some((pmap, pzone, pcid)) = self.parse_dispatch_peer() else {
                if self.helper_wait_at == 0 {
                    self.helper_wait_at = now_ms;
                }
                if now_ms - self.helper_wait_at > 30_000 {
                    self.trigger_gold_fallback(st, "Chờ acc nhả vàng > 30s");
                    return;
                }
                self.set_state("QUEST", "Chờ QLTK ghép acc nhả vàng...");
                return;
            };
            self.helper_wait_at = 0;
            if !self.move_to_spot(st, world, graph, pmap, pzone, now_ms, out) {
                self.set_state("TRAVEL", &format!("Tới chỗ acc nhả vàng Map {} K{}", pmap, pzone));
                return;
            }
            if self.helper_spot_wait_at == 0 {
                self.helper_spot_wait_at = now_ms;
            }
            if self.try_pick_gold(st, world, now_ms, true, out) {
                self.helper_spot_wait_at = now_ms;
                self.set_state("QUEST", &format!("Nhặt vàng acc phụ nhả ({})", self.gold_picks));
                return;
            }
            if now_ms - self.helper_spot_wait_at > 45_000 {
                self.trigger_gold_fallback(st, "Chờ vàng > 45s");
                return;
            }
            if let Some(h) = st.others.iter().find(|c| c.char_id == pcid).cloned() {
                if ((st.cx - h.x).abs() > 80 || (st.cy - h.y).abs() > 80) && now_ms - self.move_at > 350 {
                    self.move_at = now_ms;
                    teleport_to(st, h.x, h.y, true, out);
                }
                self.set_state("QUEST", "Chờ acc phụ nhả vàng...");
            } else {
                self.set_state("QUEST", "Chờ acc phụ quay lại khu...");
            }
            return;
        }
        if self.wait_after_revive(st, world, now_ms, self.spot_map, out) {
            return;
        }
        let sm = self.spot_map;
        let sz = self.spot_zone;
        if !self.move_to_spot(st, world, graph, sm, sz, now_ms, out) {
            self.set_state("TRAVEL", &format!("Tới Map {} K{} (nhặt vàng)", sm, sz));
            return;
        }
        if now_ms - st.map_entered_ms < 1200 {
            return;
        }
        if self.try_pick_gold(st, world, now_ms, false, out) {
            self.set_state("QUEST", &format!("Nhặt vàng của mình ({})", self.gold_picks));
            return;
        }
        self.perform_self_drop_hit(st, world, now_ms, "nhặt vàng", out);
    }

    fn do_kill_quest(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, graph: &Arc<MapGraph>, now_ms: i64, out: &mut Vec<Packet>) {
        if self.wait_after_revive(st, world, now_ms, u16::MAX, out) || self.run_ki_refill(st, world, graph, now_ms, out) {
            return;
        }
        let Some((pmap, pzone, pcid)) = self.parse_dispatch_peer() else {
            if self.helper_wait_at == 0 {
                self.helper_wait_at = now_ms;
            }
            if now_ms - self.helper_wait_at > 45_000 {
                self.helper_wait_at = 0;
                self.cancel_quest(now_ms, "không có acc clone cùng server");
                return;
            }
            self.set_state("QUEST", "Chờ QLTK ghép acc clone...");
            return;
        };
        self.helper_wait_at = 0;
        if !self.move_to_spot(st, world, graph, pmap, pzone, now_ms, out) {
            self.set_state("TRAVEL", &format!("Tới chỗ acc clone Map {} K{}", pmap, pzone));
            return;
        }
        if now_ms - st.map_entered_ms < 2000 {
            return;
        }
        let target = st.others.iter().find(|c| c.char_id == pcid).cloned();
        match target {
            None => {
                if self.helper_spot_wait_at == 0 {
                    self.helper_spot_wait_at = now_ms;
                } else if now_ms - self.helper_spot_wait_at > 60_000 {
                    self.helper_spot_wait_at = 0;
                    self.cancel_quest(now_ms, "chờ acc clone > 60s");
                    return;
                }
                self.set_state("QUEST", &format!("Chờ acc clone quay lại (hạ {})", self.kill_count));
            }
            Some(c) if c.is_die || c.hp <= 0 => {
                if c.char_id == self.kill_target_id && now_ms - self.kill_at < 3000 {
                    self.kill_target_id = 0;
                    self.kill_count += 1;
                    self.helper_spot_wait_at = now_ms;
                    if self.prog_need > 0 {
                        self.prog_done = self.prog_need.min((self.prog_done + 1).max(self.kill_count as i64));
                    }
                }
                self.set_state("QUEST", &format!("Chờ acc clone hồi sinh (hạ {})", self.kill_count));
            }
            Some(c) => {
                if !self.ensure_black_flag(st, now_ms, out) || now_ms - self.flag_seen_at < 1000 {
                    return;
                }
                if c.c_flag == 0 || c.c_flag == -1 {
                    self.set_state("QUEST", "Chờ acc clone bật cờ đen...");
                    return;
                }
                self.helper_spot_wait_at = now_ms;
                self.kill_target_id = c.char_id;
                self.kill_at = now_ms;
                self.attack_char(st, world, c.char_id, &c.name, c.x, c.y, now_ms, out);
                self.set_state("QUEST", &format!("Đánh acc clone {} ({})", c.name, self.kill_count));
            }
        }
    }

    fn do_thief_quest(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, graph: &Arc<MapGraph>, now_ms: i64, out: &mut Vec<Packet>) {
        if self.run_ki_refill(st, world, graph, now_ms, out) {
            return;
        }
        let mut maps: Vec<u16> = parse_int_list_csv(&self.profile.daily_thief_maps)
            .into_iter()
            .filter(|&v| v >= 0)
            .map(|v| v as u16)
            .collect();
        if maps.is_empty() {
            maps = vec![84, 5];
        }
        let map = maps[self.thief_idx % maps.len()];
        if st.map_id != map {
            self.nav.goto(map, st.map_id);
            out.extend(self.nav.tick(st, graph, world, now_ms));
            self.thief_map_at = now_ms;
            self.thief_queue = None;
            self.thief_ask_at = 0;
            self.thief_asks = 0;
            self.set_state("TRAVEL", &format!("Bay tới Map {} dò ăn trộm", map));
            return;
        }
        let thief = st.others.iter().filter(|c| c.char_id < 0 && c.char_id != -st.char_id && !c.is_die && c.hp > 0
            && !(c.hp <= 1 && c.char_id == self.thief_stuck_id && now_ms < self.thief_stuck_block_until)
            && {
                let nf = fold_vi(&c.name);
                nf.contains("trom") || nf.contains("thief")
            }).min_by_key(|c| (st.cx - c.x).abs() + (st.cy - c.y).abs()).cloned();
        if let Some(t) = thief {
            if t.hp <= 1 {
                if self.thief_stuck_id != t.char_id {
                    self.thief_stuck_id = t.char_id;
                    self.thief_stuck_at = now_ms;
                } else if now_ms - self.thief_stuck_at > 4000 {
                    self.thief_stuck_block_until = now_ms + 15_000;
                    self.thief_seen_at = 0;
                    return;
                }
            }
            self.thief_seen_at = now_ms;
            self.attack_char(st, world, t.char_id, &t.name, t.x, t.y, now_ms, out);
            self.set_state("QUEST", &format!("Đánh {} (K{})", t.name, st.zone_id));
            return;
        }
        if now_ms - self.thief_seen_at < 5000 {
            return;
        }
        let map_lim = (self.profile.daily_thief_map_sec.max(30) as i64) * 1000;
        if now_ms - self.thief_map_at > map_lim && maps.len() > 1 {
            self.thief_idx = (self.thief_idx + 1) % maps.len();
            self.thief_map_at = now_ms;
            self.thief_queue = None;
            return;
        }
        if self.thief_queue.is_none() {
            if now_ms - st.map_entered_ms < 2500 {
                return;
            }
            if self.thief_ask_at == 0 || now_ms - self.thief_ask_at > 8000 {
                if self.thief_asks >= 2 {
                    self.thief_queue = Some(parse_zone_range_list(&self.profile.daily_thief_zones));
                    self.thief_qi = 0;
                } else {
                    self.thief_asks += 1;
                    self.thief_ask_at = now_ms;
                    self.want_thief_zones = true;
                    out.push(tx::open_ui_zone());
                    self.set_state("ZONE", "Hỏi DS khu tìm khu đông...");
                    return;
                }
            } else {
                return;
            }
        }
        let q = self.thief_queue.as_ref().unwrap();
        if self.thief_qi >= q.len() {
            self.thief_idx = (self.thief_idx + 1) % maps.len();
            self.thief_map_at = now_ms;
            self.thief_queue = None;
            return;
        }
        let z = q[self.thief_qi];
        let stay_ms = (self.profile.daily_thief_zone_sec.max(3) as i64) * 1000;
        if st.zone_id == z {
            if self.thief_in_zone_at == 0 {
                self.thief_in_zone_at = now_ms;
            }
            if now_ms - self.thief_in_zone_at < stay_ms {
                self.set_state("QUEST", &format!("Dò ăn trộm K{}", z));
                return;
            }
            self.thief_qi += 1;
            self.thief_in_zone_at = 0;
            self.thief_zone_tries = 0;
            return;
        }
        self.thief_in_zone_at = 0;
        if self.thief_zone_tries >= 2 && now_ms - self.thief_zone_at > 15_000 {
            self.thief_qi += 1;
            self.thief_zone_tries = 0;
            return;
        }
        if now_ms - self.thief_zone_at >= 4500 {
            self.thief_zone_at = now_ms;
            self.thief_zone_tries += 1;
            out.push(tx::request_change_zone(z));
        }
        self.set_state("ZONE", &format!("Sang K{} dò ăn trộm", z));
    }

    pub(super) fn tick_helper(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, graph: &Arc<MapGraph>, now_ms: i64, out: &mut Vec<Packet>) {
        self.helper_ready = false;
        if self.handle_death(st, now_ms, out) || self.is_resting_lag(now_ms) {
            return;
        }
        if self.role == ROLE_GOLD && (self.is_no_drop_server() || st.xu < 50_000) {
            self.drop_flag(out);
            self.set_state("DONE", "Acc nhả vàng nghỉ (hết vàng / server khóa rơi)");
            return;
        }
        let map = pick_spot_map(self.profile.daily_wait_map_mode, self.profile.daily_wait_map_id, st.gender);
        let zone = if self.profile.daily_wait_zone_id >= 0 { self.profile.daily_wait_zone_id as i8 } else { 7 };
        if self.wait_after_revive(st, world, now_ms, map, out) {
            return;
        }
        if !self.move_to_spot(st, world, graph, map, zone, now_ms, out) {
            self.set_state("TRAVEL", &format!("Acc phụ tới Map {} K{}", map, zone));
            return;
        }
        self.helper_ready = true;
        self.helper_map = st.map_id as i32;
        self.helper_zone = st.zone_id as i32;

        let clients = parse_int_list_csv(&self.dispatch_clients);
        let client_here = clients.iter().find_map(|&cid| st.others.iter().find(|c| c.char_id == cid)).cloned();

        if self.role == ROLE_CLONE {
            if !self.ensure_black_flag(st, now_ms, out) {
                self.set_state("QUEST", "Clone bật cờ đen...");
            } else if let Some(c) = client_here {
                self.set_state("QUEST", &format!("Clone phục vụ {}", c.name));
            } else {
                self.set_state("QUEST", &format!("Clone đứng chờ K{}", st.zone_id));
            }
            return;
        }
        if client_here.is_none() && (self.profile.daily_wait_only_when_client || clients.is_empty()) {
            self.set_state("QUEST", &format!("Nhả vàng đứng chờ ghép cặp K{}", st.zone_id));
            return;
        }
        if let Some(c) = client_here {
            if (st.cx - c.x).abs() > 60 && now_ms - self.move_at > 350 {
                self.move_at = now_ms;
                teleport_to(st, c.x, c.y, true, out);
                return;
            }
        }
        self.perform_self_drop_hit(st, world, now_ms, "nhả vàng", out);
    }

    pub(super) fn handle_zone_list(&mut self, st: &SessionState, out: &mut Vec<Packet>) {
        if st.zones.is_empty() {
            return;
        }
        if self.want_thief_zones {
            self.want_thief_zones = false;
            let mut list: Vec<(i8, i8)> = st.zones.iter()
                .filter_map(|z| {
                    let n = z.num_players - if z.zone_id == st.zone_id { 1 } else { 0 };
                    if z.zone_id < 0 || n <= 0 { return None; }
                    if z.zone_id != st.zone_id && z.max_players > 0 && z.num_players >= z.max_players { return None; }
                    Some((z.zone_id, n))
                })
                .collect();
            list.sort_by(|a, b| b.1.cmp(&a.1));
            let queue = if list.is_empty() {
                parse_zone_range_list(&self.profile.daily_thief_zones)
            } else {
                list.into_iter().map(|(z, _)| z).collect()
            };
            self.thief_queue = Some(queue);
            self.thief_qi = 0;
            self.thief_in_zone_at = 0;
            self.thief_zone_tries = 0;
            return;
        }
        if self.waiting_mob_zone_switch {
            self.waiting_mob_zone_switch = false;
            let min_z = if self.profile.daily_mob_zone_mode == 0 {
                if (63..=83).contains(&st.map_id) { 1 } else { 2 }
            } else { 0 };
            let mut best = None;
            let mut min_pl = i8::MAX;
            for z in &st.zones {
                if z.zone_id == st.zone_id || z.zone_id < min_z { continue; }
                if z.max_players > 0 && z.num_players >= z.max_players { continue; }
                if z.num_players < min_pl {
                    min_pl = z.num_players;
                    best = Some(z.zone_id);
                }
            }
            if let Some(z) = best {
                out.push(tx::request_change_zone(z));
            }
        }
    }
}
