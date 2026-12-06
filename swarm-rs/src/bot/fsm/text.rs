use std::sync::Arc;

use super::helpers::{find_level_menu, find_menu_kw, locked_map_reason};
use super::{BotEvent, BotFsm, DailyState, NpcGoal, ROLE_QUEST};
use crate::bot::mob_db::{
    classify_quest, parse_fraction, parse_gold_need, parse_mob_from_text_with_meta,
    parse_picked_gold, parse_target_count, pick_spot_map, QuestKind,
};
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::text::fold_vi;
use crate::world::graph::MapGraph;
use crate::world::shared::SharedWorld;
use crate::world::xmap::teleport_to;

impl BotFsm {
    pub(super) fn drain_texts(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, now_ms: i64, out: &mut Vec<Packet>) {
        let msgs: Vec<String> = st.pending_dialog_queue.drain(..).chain(st.pending_info_queue.drain(..)).collect();
        for raw in msgs {
            self.handle_text(st, world, &raw, now_ms, out);
        }
    }

    pub(super) fn handle_text(&mut self, st: &SessionState, world: &Arc<SharedWorld>, raw: &str, now_ms: i64, out: &mut Vec<Packet>) {
        let f = fold_vi(raw);
        if f.is_empty() {
            return;
        }
        if f.contains("baotri") {
            let kind = if f.contains("1phut") || f.contains("dangbaotri") {
                "server_maintenance"
            } else {
                "maint_notice"
            };
            self.pending_events.push(BotEvent {
                kind: kind.into(),
                message: if kind == "server_maintenance" { format!("imminent|{}", raw.trim()) } else { raw.trim().to_string() },
            });
            return;
        }
        if self.role != ROLE_QUEST {
            return;
        }
        // Progress text check
        if let Some((a, b)) = parse_fraction(raw) {
            if b > 0 && (f.contains("nhiemvu") || f.contains("bomong")
                || (self.state == DailyState::DoQuest
                    && (f.contains("ha") || f.contains("tieudiet") || f.contains("danhbai") || f.contains("quai") || f.contains("vang") || f.contains("nguoi") || f.contains("trom"))))
            {
                self.prog_done = a;
                self.prog_need = b;
                self.last_server_gold_prog_at = now_ms;
                let trimmed = raw.replace(['\r', '\n'], " ").trim().to_string();
                if !trimmed.is_empty() && trimmed != self.last_progress_text {
                    self.last_progress_text = trimmed.clone();
                    self.log_daily(format!("Tiến độ: {}", trimmed));
                }
                if self.state == DailyState::DoQuest && a >= b {
                    self.complete = true;
                    self.leave_quest();
                    self.nav.cancel();
                    self.start_talk(NpcGoal::Claim, now_ms);
                    return;
                }
                if (self.state == DailyState::Idle || (self.state == DailyState::Npc && self.goal == NpcGoal::Accept))
                    && f.contains("nhiemvuhangngay")
                {
                    if a >= b {
                        self.complete = true;
                        self.leave_quest();
                        self.nav.cancel();
                        self.start_talk(NpcGoal::Claim, now_ms);
                        return;
                    }
                    if classify_quest(&f) != QuestKind::None {
                        self.nav.cancel();
                        self.on_quest_text(st, world, raw, &f, now_ms);
                        return;
                    }
                }
            }
        }
        if self.state == DailyState::DoQuest && self.quest_kind == QuestKind::Gold && f.contains("vang") {
            if let Some(v) = parse_picked_gold(&f) {
                if self.prog_need <= 0 && self.quest_need > 0 {
                    self.prog_need = self.quest_need;
                }
                self.prog_done = if self.prog_need > 0 {
                    self.prog_need.min(self.prog_done + v)
                } else {
                    self.prog_done + v
                };
                self.last_server_gold_prog_at = now_ms;
            }
        }
        if (f.contains("hetnhiemvu") || f.contains("hetluotnhiemvu") || f.contains("hetluotnhan"))
            && (f.contains("homnay") || f.contains("ngaymai") || f.contains("trongngay") || f.contains("hangngay"))
        {
            self.mark_day_done(out);
            return;
        }
        if f.contains("nhiemvudahoanthanh") || f.contains("dahoanthanhnhiemvu") || f.contains("nhiemvuhoanthanh") || (f.contains("hoanthanh") && f.contains("bomong")) {
            let has_claim = f.contains("bomong") || f.contains("nhanthuong");
            if let Some((a, b)) = parse_fraction(raw) {
                if !has_claim && b > 0 && a < b {
                    self.prog_done = a;
                    self.prog_need = b;
                    return;
                }
            }
            if self.prog_need > 0 {
                self.prog_done = self.prog_need;
            }
            self.complete = true;
            self.leave_quest();
            self.nav.cancel();
            self.start_talk(NpcGoal::Claim, now_ms);
            return;
        }
        if f.contains("khuvucdaday") {
            if self.state == DailyState::DoQuest && self.quest_kind == QuestKind::Gold && self.profile.daily_gold_zone_mode != 1 {
                self.spot_zone = self.next_rand_zone();
                self.zone_tries = 0;
                self.zone_give_up = false;
            } else if self.state == DailyState::DoQuest && (self.quest_kind == QuestKind::Mob || self.farm_gold) {
                self.waiting_mob_zone_switch = true;
                out.push(tx::open_ui_zone());
            }
            return;
        }
        if f.contains("khongthenhat") {
            if self.last_gold_item >= 0 && now_ms - self.last_gold_at < 3000 {
                self.gold_block_at.insert(self.last_gold_item, now_ms);
            }
            return;
        }
        if f.contains("chuathedenkhuvuc") && self.state == DailyState::DoQuest {
            self.cancel_quest(now_ms, "chưa tới được map nhiệm vụ");
            return;
        }

        if self.state != DailyState::Wait && self.state != DailyState::Npc {
            return;
        }
        let npc_map = if self.profile.daily_npc_map > 0 { self.profile.daily_npc_map as u16 } else { 47 };
        if st.map_id != npc_map {
            return;
        }
        if f.contains("nhiemvucuabanla") && !f.contains("nhiemvucapdo") && !f.contains("thoigiannhannhiemvu") && !f.contains("diadiem") && !f.contains("bomong") {
            return;
        }
        if f.contains("thoigiannhannhiemvu") || f.contains("nhiemvucapdo") || f.contains("nhiemvucuaban") || f.contains("danglamnhiemvu") || f.contains("diadiem") || f.contains("antrom") || f.contains("hanguoi") || f.contains("danhbai") || f.contains("nhatvang") {
            self.on_quest_text(st, world, raw, &f, now_ms);
        }
    }

    fn on_quest_text(&mut self, st: &SessionState, world: &Arc<SharedWorld>, raw: &str, f: &str, now_ms: i64) {
        if self.state == DailyState::Npc && self.goal == NpcGoal::Cancel {
            return;
        }
        let kind = classify_quest(f);
        let ongoing = (f.contains("danglamnhiemvu") || f.contains("chuahoanthanh")) && !f.contains("thoigiannhannhiemvu") && !f.contains("diadiem");
        if ongoing {
            if kind != QuestKind::None && !self.is_quest_enabled(kind) {
                self.quest_kind = kind;
                self.quest_summary = kind.label().to_string();
                self.leave_quest();
                self.state = DailyState::Npc;
                self.goal = NpcGoal::Cancel;
                self.pick_at = now_ms;
                self.count_cancel_burst(now_ms);
                return;
            }
            self.state = DailyState::Npc;
            self.goal = NpcGoal::Accept;
            self.pick_at = now_ms;
            return;
        }
        if kind == QuestKind::None {
            return;
        }
        self.complete = false;
        self.quest_kind = kind;
        self.quest_at = now_ms;
        self.quest_summary = kind.label().to_string();
        if !self.is_quest_enabled(kind) {
            self.cancel_quest(now_ms, "loại đã tắt");
            return;
        }
        if !self.setup_quest(st, world, kind, raw, f, now_ms) {
            return;
        }
        if let Some((a, b)) = parse_fraction(raw) {
            self.prog_done = a;
            self.prog_need = b;
        } else if kind == QuestKind::Gold && self.quest_need > 0 {
            self.prog_done = 0;
            self.prog_need = self.quest_need;
        } else if let Some(need) = parse_target_count(f) {
            self.prog_done = 0;
            self.prog_need = need;
        }
        self.state = DailyState::DoQuest;
        let summary = self.quest_summary.clone();
        self.log_daily(format!("Bắt đầu: {}", summary));
    }

    fn setup_quest(&mut self, st: &SessionState, world: &Arc<SharedWorld>, kind: QuestKind, raw: &str, f: &str, now_ms: i64) -> bool {
        self.leave_quest();
        self.wait_tries = 0;
        self.deaths = 0;
        self.gold_picks = 0;
        self.farm_gold = false;
        self.quest_need = 0;
        self.prog_done = 0;
        self.prog_need = 0;

        match kind {
            QuestKind::Mob => {
                let (map_names, mob_meta) = world
                    .meta
                    .read()
                    .map(|m| (m.map_names.clone(), m.mobs.clone()))
                    .unwrap_or_default();
                let Some((mid, tid, name)) = parse_mob_from_text_with_meta(raw, &map_names, &mob_meta) else {
                    if f.contains("nguoi") && self.is_quest_enabled(QuestKind::Kill) {
                        self.quest_kind = QuestKind::Kill;
                        self.quest_summary = "Hạ người: đánh acc clone".into();
                        return true;
                    }
                    self.cancel_quest(now_ms, "không đọc được quái/map");
                    return false;
                };
                if let Some(why) = locked_map_reason(st.task.task_id, mid) {
                    self.cancel_quest(now_ms, why);
                    return false;
                }
                self.q_map = mid;
                self.q_mob_tpl = Some(tid);
                self.q_mob_name = name.clone();
                self.quest_summary = format!("Pem {} (Map {})", name, mid);
                true
            }
            QuestKind::Gold => {
                let way = self.profile.daily_gold_way;
                self.quest_need = parse_gold_need(f);
                self.farm_gold = way == 2 || (way == 0 && self.is_low_gold(st)) || (way != 2 && self.is_no_drop_server());
                self.no_drop_deaths = 0;
                if self.farm_gold {
                    self.setup_gold_farm(st);
                } else {
                    self.spot_map = pick_spot_map(self.profile.daily_gold_spot_mode, self.profile.daily_gold_spot_map, st.gender);
                    self.spot_zone = if self.profile.daily_gold_zone_mode == 1 {
                        self.profile.daily_gold_zone_id as i8
                    } else {
                        self.next_rand_zone()
                    };
                    self.quest_summary = if way == 1 {
                        "Nhặt vàng acc phụ nhả".into()
                    } else {
                        format!("Nhặt vàng Map {} K{}", self.spot_map, self.spot_zone)
                    };
                }
                true
            }
            QuestKind::Kill => {
                self.kill_count = 0;
                self.quest_summary = "Hạ người: đánh acc clone".into();
                true
            }
            QuestKind::Thief => {
                self.thief_idx = 0;
                self.thief_map_at = now_ms;
                self.thief_zone_at = now_ms;
                self.thief_seen_at = 0;
                self.thief_queue = None;
                self.thief_asks = 0;
                self.quest_summary = "Săn ăn trộm".into();
                true
            }
            QuestKind::None => false,
        }
    }

    pub(super) fn talk_bo_mong(&mut self, st: &mut SessionState, world: &Arc<SharedWorld>, graph: &Arc<MapGraph>, now_ms: i64, out: &mut Vec<Packet>) {
        let npc_map = if self.profile.daily_npc_map > 0 { self.profile.daily_npc_map as u16 } else { 47 };
        let npc_id = if self.profile.daily_npc_id > 0 { self.profile.daily_npc_id as i16 } else { 17 };

        if st.map_id != npc_map {
            st.menu = None;
            self.nav.goto(npc_map, st.map_id);
            out.extend(self.nav.tick(st, graph, world, now_ms));
            self.set_state("TRAVEL", &format!("Bay tới Bò Mộng (Map {})", npc_map));
            return;
        }
        if self.npc_since == 0 {
            self.npc_since = now_ms;
        }
        let Some(npc) = st.npcs.iter().find(|n| n.template_id as i16 == npc_id).cloned() else {
            self.set_state("QUEST", "Tìm NPC Bò Mộng...");
            return;
        };
        if (st.cx - npc.x).abs() > 60 || (st.cy - npc.y).abs() > 60 {
            if now_ms - self.move_at > 65 {
                self.move_at = now_ms;
                teleport_to(st, npc.x, npc.y, true, out);
            }
            self.set_state("QUEST", "Lại gần Bò Mộng...");
            return;
        }
        let Some(menu) = st.menu.clone() else {
            if now_ms - self.pick_at < 950 {
                return;
            }
            if now_ms - self.open_at > 1800 {
                if self.opens >= 5 {
                    self.talk_fail(now_ms, "Bò Mộng không mở menu");
                    return;
                }
                self.open_at = now_ms;
                self.opens += 1;
                st.last_opened_npc_id = npc_id;
                out.push(tx::open_menu(npc_id));
            }
            self.set_state("QUEST", "Nói chuyện Bò Mộng...");
            return;
        };
        if now_ms - self.pick_at < 380 {
            return;
        }
        let caps: Vec<String> = menu.options.iter().map(|s| fold_vi(s)).collect();
        let claim = find_menu_kw(&caps, "nhanthuong");
        let cancel = find_menu_kw(&caps, "huynhiemvu").or_else(|| find_menu_kw(&caps, "huynv"));
        let lvl = find_level_menu(&caps, self.profile.daily_level);
        let detail = find_menu_kw(&caps, "chitietnhiemvu");
        let daily_menu = find_menu_kw(&caps, "nhiemvuhangngay").or_else(|| find_menu_kw(&caps, "hangngay"));
        let confirm = find_menu_kw(&caps, "dongy").or_else(|| find_menu_kw(&caps, "ok"));

        let choice = match self.goal {
            NpcGoal::Cancel => {
                if let Some(i) = cancel { Some((i, 2)) }
                else if let Some(i) = claim { Some((i, 1)) }
                else if let Some(i) = daily_menu { Some((i, 5)) }
                else if let Some(i) = detail.or(lvl) {
                    self.complete = false;
                    self.goal = NpcGoal::Accept;
                    Some((i, if detail.is_some() { 4 } else { 3 }))
                } else if let Some(i) = confirm {
                    Some((i, 6))
                } else { None }
            }
            NpcGoal::Accept | NpcGoal::Claim => {
                if let Some(i) = claim { Some((i, 1)) }
                else if self.goal == NpcGoal::Accept && detail.is_some() { Some((detail.unwrap(), 4)) }
                else if self.goal == NpcGoal::Accept && lvl.is_some() { Some((lvl.unwrap(), 3)) }
                else if let Some(i) = daily_menu { Some((i, 5)) }
                else if self.goal == NpcGoal::Claim && (detail.is_some() || lvl.is_some()) {
                    self.complete = false;
                    self.goal = NpcGoal::Accept;
                    Some((detail.or(lvl).unwrap(), if detail.is_some() { 4 } else { 3 }))
                } else { None }
            }
        };

        let Some((idx, what)) = choice else {
            st.menu = None;
            self.talk_fail(now_ms, "Menu thiếu dòng cần");
            return;
        };

        if menu.use_cmd22 {
            out.push(tx::menu(npc_id as i8, idx as i8, 0));
        } else {
            out.push(tx::confirm_menu(npc_id, idx as i8));
        }
        st.menu = None;
        self.pick_at = now_ms;
        self.open_at = now_ms;
        self.opens = 0;

        match what {
            1 => {
                self.done_count += 1;
                self.complete = false;
                self.quest_kind = QuestKind::None;
                self.quest_summary.clear();
                self.prog_done = 0;
                self.prog_need = 0;
                self.goal = NpcGoal::Accept;
                let msg = format!("Hoàn thành NV Bò Mộng #{}", self.done_count);
                self.pending_events.push(BotEvent { kind: "daily_quest_done".into(), message: msg });
            }
            2 => {
                self.cancel_count += 1;
                self.quest_kind = QuestKind::None;
                self.quest_summary.clear();
                self.prog_done = 0;
                self.prog_need = 0;
                self.goal = NpcGoal::Accept;
            }
            3 | 4 => {
                self.state = DailyState::Wait;
                self.wait_at = now_ms;
            }
            _ => {}
        }
    }
}
