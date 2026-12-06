use super::{BotEvent, BotFsm, DailyState, NpcGoal};
use crate::bot::mob_db::QuestKind;
use crate::proto::codec::Packet;
use crate::state::SessionState;
use crate::text::fold_vi;

const LEVEL_FOLD: [&str; 3] = ["de", "kho", "sieukho"];

impl BotFsm {
    pub(super) fn parse_dispatch_peer(&self) -> Option<(u16, i8, i32)> {
        let p: Vec<&str> = self.dispatch_peer.split('|').collect();
        if p.len() < 3 {
            return None;
        }
        let m = p[0].trim().parse::<u16>().ok()?;
        let z = p[1].trim().parse::<i8>().ok()?;
        let cid = p[2].trim().parse::<i32>().ok()?;
        Some((m, z, cid))
    }

    pub(super) fn setup_gold_farm(&mut self, st: &SessionState) {
        let mid = if self.profile.daily_gold_farm_map >= 0 {
            self.profile.daily_gold_farm_map as u16
        } else if st.task.task_id < 22 {
            10
        } else if st.task.task_id <= 23 {
            68
        } else if st.task.task_id <= 25 {
            77
        } else {
            80
        };
        self.q_map = mid;
        self.q_mob_tpl = None;
        self.q_mob_name = "mọi quái".into();
        self.q_zone = -1;
        self.zone_checked = false;
        self.quest_summary = format!("Nhặt vàng: đánh quái Map {}", mid);
    }

    pub(super) fn trigger_gold_fallback(&mut self, st: &SessionState, reason: &str) {
        self.fallback_self = true;
        self.helper_wait_at = 0;
        self.helper_spot_wait_at = 0;
        if self.is_low_gold(st) || self.is_no_drop_server() {
            self.farm_gold = true;
            self.setup_gold_farm(st);
        } else {
            self.quest_summary = format!("Nhặt vàng Map {} K{}", self.spot_map, self.spot_zone);
        }
        self.log_daily(format!("{} -> dự phòng", reason));
    }

    pub(super) fn is_low_gold(&self, st: &SessionState) -> bool {
        st.xu < 50_000i64.max(self.quest_need / 20)
    }

    pub(super) fn is_no_drop_server(&self) -> bool {
        let k = fold_vi(&self.server_host);
        k.contains("super") || self.no_drop_servers.contains(&k)
    }

    pub(super) fn trigger_lag_rest(&mut self, now_ms: i64, why: &str) {
        let base = self.profile.daily_lag_rest_sec.clamp(10, 600) as i64;
        self.rest_streak = if self.last_rest_end > 0 && now_ms - self.last_rest_end < 300_000 {
            (self.rest_streak + 1).min(3)
        } else {
            0
        };
        let sec = (base << self.rest_streak).min(600);
        self.rest_until = now_ms + sec * 1000;
        self.pending_hit = false;
        self.no_dmg_hits = 0;
        self.log_daily(format!("Server lag ({}) -> nghỉ {}s", why, sec));
    }

    pub(super) fn is_resting_lag(&mut self, now_ms: i64) -> bool {
        if self.rest_until == 0 {
            return false;
        }
        if now_ms < self.rest_until {
            self.set_state("BUFF", &format!("Nghỉ lag còn {}s...", (self.rest_until - now_ms + 999) / 1000));
            return true;
        }
        self.rest_until = 0;
        self.last_rest_end = now_ms;
        false
    }

    pub(super) fn check_npc_stuck(&mut self, st: &SessionState, now_ms: i64) {
        let npc_map = if self.profile.daily_npc_map > 0 { self.profile.daily_npc_map as u16 } else { 47 };
        if (self.state != DailyState::Npc && self.state != DailyState::Wait) || st.map_id != npc_map {
            self.npc_since = 0;
            return;
        }
        if self.npc_since == 0 {
            self.npc_since = now_ms;
        }
        if self.profile.daily_npc_stuck_sec <= 0 {
            return;
        }
        let lim = (self.profile.daily_npc_stuck_sec.max(30) as i64) * 1000;
        if now_ms - self.npc_since > lim {
            self.npc_since = 0;
            self.nav.cancel();
            self.backoff_until = now_ms + 3000;
            self.start_talk(NpcGoal::Accept, now_ms);
        }
    }

    pub(super) fn start_talk(&mut self, goal: NpcGoal, now_ms: i64) {
        let npc_map = if self.profile.daily_npc_map > 0 { self.profile.daily_npc_map as u16 } else { 47 };
        if self.nav.target_map.is_some() && self.nav.target_map != Some(npc_map) {
            self.nav.cancel();
        }
        if self.state != DailyState::Npc && self.state != DailyState::Wait {
            self.npc_since = 0;
        }
        self.goal = goal;
        self.state = DailyState::Npc;
        self.open_at = 0;
        self.pick_at = now_ms - 2000;
        self.opens = 0;
        self.talk_fails = 0;
    }

    pub(super) fn talk_fail(&mut self, now_ms: i64, why: &str) {
        self.opens = 0;
        self.open_at = now_ms;
        self.talk_fails += 1;
        if self.talk_fails >= 3 {
            self.talk_fails = 0;
            self.backoff_until = now_ms + 60_000;
            self.log_daily(format!("{} -> nghỉ 60s", why));
        }
    }

    pub(super) fn wait_quest_text(&mut self, now_ms: i64) {
        if now_ms - self.wait_at < 5000 {
            self.set_state("QUEST", "Chờ máy chủ báo nhiệm vụ...");
            return;
        }
        self.wait_tries += 1;
        if self.wait_tries >= 4 {
            self.wait_tries = 0;
            self.backoff_until = now_ms + 30_000;
        }
        self.start_talk(self.goal, now_ms);
    }

    pub(super) fn cancel_quest(&mut self, now_ms: i64, why: &str) {
        self.log_daily(format!("Hủy NV ({})", why));
        self.leave_quest();
        self.nav.cancel();
        self.start_talk(NpcGoal::Cancel, now_ms);
        self.count_cancel_burst(now_ms);
    }

    pub(super) fn count_cancel_burst(&mut self, now_ms: i64) {
        if now_ms - self.cancel_burst_at > 15_000 {
            self.cancel_burst_at = now_ms;
            self.cancel_burst = 0;
        }
        self.cancel_burst += 1;
        if self.cancel_burst >= 4 {
            self.cancel_burst = 0;
            self.cancel_burst_at = now_ms;
            self.backoff_until = now_ms + 30_000;
            self.log_daily("Hủy liên tục 4 lần/15s -> nghỉ 30s");
        }
    }

    pub(super) fn mark_day_done(&mut self, out: &mut Vec<Packet>) {
        self.done_day = today_ymd();
        self.leave_quest();
        self.state = DailyState::DayDone;
        self.quest_kind = QuestKind::None;
        self.quest_summary.clear();
        self.nav.cancel();
        self.drop_flag(out);
        let end_mode = if self.profile.daily_on_day_done.is_empty() {
            "stand_still".to_string()
        } else {
            self.profile.daily_on_day_done.clone()
        };
        let payload = format!("{}|{}|{}|{}", self.done_day, self.done_count, self.cancel_count, end_mode);
        self.pending_events.push(BotEvent { kind: "daily_day_done".into(), message: payload });
    }

    pub(super) fn leave_quest(&mut self) {
        self.fallback_self = false;
        self.zone_give_up = false;
        self.waiting_mob_zone_switch = false;
        self.want_thief_zones = false;
        self.refill_going = false;
        self.last_move_map = u16::MAX;
        self.last_move_zone = -1;
        self.helper_wait_at = 0;
        self.helper_spot_wait_at = 0;
        self.spot_arrive = 0;
        self.zone_tries = 0;
        self.nav_fail_count = 0;
        self.last_progress_text.clear();
        self.gold_try_at.clear();
        self.gold_block_at.clear();
        self.gold_try_count.clear();
    }

    pub(super) fn is_quest_enabled(&self, kind: QuestKind) -> bool {
        match kind {
            QuestKind::Mob => self.profile.daily_do_mob,
            QuestKind::Gold => self.profile.daily_do_gold,
            QuestKind::Kill => self.profile.daily_do_kill,
            QuestKind::Thief => self.profile.daily_do_thief,
            QuestKind::None => false,
        }
    }
}

pub(super) fn locked_map_reason(task_id: i16, map_id: u16) -> Option<&'static str> {
    if task_id <= 0 {
        return None;
    }
    if (92..=103).contains(&map_id) && map_id != 95 && map_id != 101 && task_id < 25 {
        return Some("chưa mở map Tương Lai");
    }
    if (105..=110).contains(&map_id) && task_id <= 30 {
        return Some("chưa mở map Cold");
    }
    if (63..=83).contains(&map_id) && task_id < 22 {
        return Some("chưa mở map Nappa");
    }
    None
}

pub(super) fn find_menu_kw(caps: &[String], kw: &str) -> Option<usize> {
    caps.iter().position(|c| !c.is_empty() && c.contains(kw))
}

pub(super) fn find_level_menu(caps: &[String], level: i32) -> Option<usize> {
    let lv = if (0..=2).contains(&level) { level as usize } else { 2 };
    let w = LEVEL_FOLD[lv];
    let strip = |s: &str| -> String {
        let mut c = s.to_string();
        for p in ["nhiemvu", "muc", "cap", "do"] {
            if let Some(rest) = c.strip_prefix(p) {
                if rest.len() > 1 {
                    c = rest.to_string();
                }
            }
        }
        c
    };
    caps.iter().position(|c| strip(c) == w).or_else(|| {
        caps.iter().position(|c| {
            let sc = strip(c);
            sc.starts_with(w) && sc.len() > w.len() && !sc.as_bytes()[w.len()].is_ascii_alphabetic()
        })
    })
}

pub(super) fn today_ymd() -> String {
    use std::time::{SystemTime, UNIX_EPOCH};
    // Approximate UTC+7 (Vietnam timezone) calendar date without extra crates
    let secs = SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_secs() as i64).unwrap_or(0) + 7 * 3600;
    let days = secs.div_euclid(86_400);
    let (y, m, d) = civil_from_days(days);
    format!("{:04}-{:02}-{:02}", y, m, d)
}

fn civil_from_days(z: i64) -> (i64, u32, u32) {
    let z = z + 719_468;
    let era = z.div_euclid(146_097);
    let doe = (z - era * 146_097) as u64;
    let yoe = (doe - doe / 1460 + doe / 36524 - doe / 146_096) / 365;
    let y = yoe as i64 + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let m = if mp < 10 { mp + 3 } else { mp - 9 };
    (y + if m <= 2 { 1 } else { 0 }, m as u32, d as u32)
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;
    use super::*;
    use crate::bot::profile::FarmProfile;
    use crate::world::shared::SharedWorld;

    fn test_world() -> Arc<SharedWorld> {
        Arc::new(SharedWorld {
            assets_res_dir: std::path::PathBuf::new(),
            info_blob: Vec::new(),
            tile_sets: std::sync::RwLock::new(Default::default()),
            map_grids: std::sync::RwLock::new(Default::default()),
            meta: std::sync::RwLock::new(Default::default()),
        })
    }

    #[test]
    fn quest_text_transitions_fsm_and_sets_need_role() {
        let mut prof = FarmProfile::default();
        prof.daily_do_kill = true;
        let mut fsm = BotFsm::new(prof);
        fsm.state = DailyState::Wait;
        let mut st = SessionState::default();
        st.map_id = 47;
        let world = test_world();
        let mut out = Vec::new();
        fsm.handle_text(&st, &world, "Nhiệm vụ cấp độ Siêu khó: Đánh bại 15 người chơi khác", 1000, &mut out);
        assert_eq!(fsm.quest_kind, QuestKind::Kill);
        assert_eq!(fsm.need_role(), "kill");
    }

    #[test]
    fn day_done_emits_event_and_locks_state() {
        let mut fsm = BotFsm::new(FarmProfile::default());
        let st = SessionState::default();
        let world = test_world();
        let mut out = Vec::new();
        fsm.handle_text(&st, &world, "Bạn đã hết nhiệm vụ hàng ngày hôm nay, hãy quay lại vào ngày mai", 2000, &mut out);
        assert_eq!(fsm.state, DailyState::DayDone);
        assert!(fsm.pending_events.iter().any(|e| e.kind == "daily_day_done"));
    }

    #[test]
    fn live_fraction_reaching_target_triggers_claim() {
        let mut fsm = BotFsm::new(FarmProfile::default());
        fsm.state = DailyState::DoQuest;
        fsm.quest_kind = QuestKind::Mob;
        let st = SessionState::default();
        let world = test_world();
        let mut out = Vec::new();
        fsm.handle_text(&st, &world, "Nhiệm vụ hàng ngày: Hạ 23/23 Lính tai dài tại Đồi cây Fide", 3000, &mut out);
        assert_eq!(fsm.prog_done, 23);
        assert_eq!(fsm.prog_need, 23);
        assert_eq!(fsm.state, DailyState::Npc);
        assert_eq!(fsm.goal, NpcGoal::Claim);
    }
}
