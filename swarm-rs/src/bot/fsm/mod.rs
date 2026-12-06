use std::collections::{HashMap, HashSet, VecDeque};
use std::sync::Arc;

use crate::bot::mob_db::QuestKind;
use crate::bot::profile::FarmProfile;
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::world::graph::MapGraph;
use crate::world::shared::SharedWorld;
use crate::world::xmap::Navigator;

mod combat;
mod helpers;
mod quests;
mod text;

pub const ROLE_QUEST: i32 = 0;
pub const ROLE_GOLD: i32 = 1;
pub const ROLE_CLONE: i32 = 2;

#[derive(Debug, Clone)]
pub struct BotEvent {
    pub kind: String,
    pub message: String,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum DailyState {
    Idle,
    Npc,
    Wait,
    DoQuest,
    DayDone,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum NpcGoal {
    Accept,
    Claim,
    Cancel,
}

pub struct BotFsm {
    pub profile: FarmProfile,
    pub nav: Navigator,
    pub account_id: String,
    pub server_host: String,
    pub override_map_id: Option<u16>,
    pub override_zone_mode: String,
    pub override_zone_id: i8,

    pub paused: bool,
    pub sleeping: bool,
    pub should_exit: bool,
    pub fsm_state: String,
    pub status_text: String,
    pub pending_events: Vec<BotEvent>,

    pub role: i32,
    pub quest_kind: QuestKind,
    pub quest_summary: String,
    pub done_count: i32,
    pub cancel_count: i32,
    pub prog_done: i64,
    pub prog_need: i64,
    pub done_day: String,
    pub helper_ready: bool,
    pub helper_map: i32,
    pub helper_zone: i32,
    pub dispatch_peer: String,
    pub dispatch_clients: String,
    pub target_mob: String,
    pub active_skill: String,
    hit_window_ms: VecDeque<i64>,

    state: DailyState,
    goal: NpcGoal,
    open_at: i64,
    pick_at: i64,
    wait_at: i64,
    backoff_until: i64,
    npc_since: i64,
    quest_at: i64,
    opens: i32,
    wait_tries: i32,
    talk_fails: i32,
    cancel_burst_at: i64,
    cancel_burst: i32,
    complete: bool,
    last_log: String,
    last_progress_text: String,
    last_nav_fail_seen_ms: i64,
    nav_fail_count: i32,

    q_map: u16,
    q_mob_tpl: Option<i16>,
    q_mob_name: String,
    q_zone: i8,
    zone_checked: bool,
    no_mob_at: i64,
    last_mob_zone_ask_at: i64,
    waiting_mob_zone_switch: bool,

    spot_map: u16,
    spot_zone: i8,
    last_move_map: u16,
    last_move_zone: i8,
    spot_arrive: i64,
    zone_try_at: i64,
    zone_tries: i32,
    zone_give_up: bool,

    flag_at: i64,
    flag_seen_at: i64,
    used_flag: bool,
    hit_at: i64,
    move_at: i64,
    dead_at: i64,
    revive_at: i64,
    alive_at: i64,
    rest_until: i64,
    last_rest_end: i64,
    rest_streak: i32,
    pending_hit: bool,
    hit_hp: i64,
    no_dmg_hits: i32,
    gold_at_hit: i64,
    no_drop_deaths: i32,
    deaths: i32,
    no_drop_servers: HashSet<String>,

    farm_gold: bool,
    fallback_self: bool,
    quest_need: i64,
    helper_wait_at: i64,
    helper_spot_wait_at: i64,
    gold_picks: i32,
    last_gold_item: i16,
    last_gold_at: i64,
    xu_at_pick: i64,
    xu_pick_watch_at: i64,
    last_server_gold_prog_at: i64,
    gold_try_at: HashMap<i16, i64>,
    gold_block_at: HashMap<i16, i64>,
    gold_try_count: HashMap<i16, i32>,

    kill_count: i32,
    kill_target_id: i32,
    kill_at: i64,

    thief_idx: usize,
    thief_map_at: i64,
    thief_zone_at: i64,
    thief_seen_at: i64,
    thief_ask_at: i64,
    thief_in_zone_at: i64,
    thief_asks: i32,
    thief_zone_tries: i32,
    thief_queue: Option<Vec<i8>>,
    thief_qi: usize,
    want_thief_zones: bool,
    thief_stuck_id: i32,
    thief_stuck_at: i64,
    thief_stuck_block_until: i64,

    bean_at: i64,
    refill_going: bool,
    refill_enter_home_at: i64,
    refill_cooldown_until: i64,
    chicken_at: i64,
    pending_zone_switch: Option<i8>,
    pending_captcha_answer: Option<String>,
    captcha_char_at: i64,
    mob_track_id: Option<u8>,
    mob_track_hp: i64,
    mob_stale_hits: u8,
    mob_ignore_until: HashMap<u8, i64>,
    rng_seed: u64,
}

impl BotFsm {
    pub fn new(profile: FarmProfile) -> Self {
        let role = profile.daily_role.clamp(ROLE_QUEST, ROLE_CLONE);
        let done_day = profile.daily_done_date.clone();
        Self {
            profile,
            nav: Navigator::default(),
            account_id: String::new(),
            server_host: String::new(),
            override_map_id: None,
            override_zone_mode: String::new(),
            override_zone_id: -1,
            paused: false,
            sleeping: false,
            should_exit: false,
            fsm_state: "IDLE".into(),
            status_text: "Khởi động".into(),
            pending_events: Vec::new(),
            role,
            quest_kind: QuestKind::None,
            quest_summary: String::new(),
            done_count: 0,
            cancel_count: 0,
            prog_done: 0,
            prog_need: 0,
            done_day,
            helper_ready: false,
            helper_map: -1,
            helper_zone: -1,
            dispatch_peer: String::new(),
            dispatch_clients: String::new(),
            target_mob: String::new(),
            active_skill: String::new(),
            hit_window_ms: VecDeque::new(),
            state: DailyState::Idle,
            goal: NpcGoal::Accept,
            open_at: 0,
            pick_at: -3000,
            wait_at: 0,
            backoff_until: 0,
            npc_since: 0,
            quest_at: 0,
            opens: 0,
            wait_tries: 0,
            talk_fails: 0,
            cancel_burst_at: 0,
            cancel_burst: 0,
            complete: false,
            last_log: String::new(),
            last_progress_text: String::new(),
            last_nav_fail_seen_ms: 0,
            nav_fail_count: 0,
            q_map: 0,
            q_mob_tpl: None,
            q_mob_name: String::new(),
            q_zone: -1,
            zone_checked: false,
            no_mob_at: 0,
            last_mob_zone_ask_at: 0,
            waiting_mob_zone_switch: false,
            spot_map: 42,
            spot_zone: 7,
            last_move_map: u16::MAX,
            last_move_zone: -1,
            spot_arrive: 0,
            zone_try_at: 0,
            zone_tries: 0,
            zone_give_up: false,
            flag_at: 0,
            flag_seen_at: 0,
            used_flag: false,
            hit_at: 0,
            move_at: 0,
            dead_at: 0,
            revive_at: 0,
            alive_at: 0,
            rest_until: 0,
            last_rest_end: 0,
            rest_streak: 0,
            pending_hit: false,
            hit_hp: -1,
            no_dmg_hits: 0,
            gold_at_hit: -1,
            no_drop_deaths: 0,
            deaths: 0,
            no_drop_servers: HashSet::new(),
            farm_gold: false,
            fallback_self: false,
            quest_need: 0,
            helper_wait_at: 0,
            helper_spot_wait_at: 0,
            gold_picks: 0,
            last_gold_item: -1,
            last_gold_at: 0,
            xu_at_pick: -1,
            xu_pick_watch_at: 0,
            last_server_gold_prog_at: 0,
            gold_try_at: HashMap::new(),
            gold_block_at: HashMap::new(),
            gold_try_count: HashMap::new(),
            kill_count: 0,
            kill_target_id: 0,
            kill_at: 0,
            thief_idx: 0,
            thief_map_at: 0,
            thief_zone_at: 0,
            thief_seen_at: 0,
            thief_ask_at: 0,
            thief_in_zone_at: 0,
            thief_asks: 0,
            thief_zone_tries: 0,
            thief_queue: None,
            thief_qi: 0,
            want_thief_zones: false,
            thief_stuck_id: 0,
            thief_stuck_at: 0,
            thief_stuck_block_until: 0,
            bean_at: 0,
            refill_going: false,
            refill_enter_home_at: 0,
            refill_cooldown_until: 0,
            chicken_at: 0,
            pending_zone_switch: None,
            pending_captcha_answer: None,
            captcha_char_at: 0,
            mob_track_id: None,
            mob_track_hp: 0,
            mob_stale_hits: 0,
            mob_ignore_until: HashMap::new(),
            rng_seed: 0x9E37_79B9_7F4A_7C15,
        }
    }

    pub fn set_state(&mut self, fsm: &str, text: &str) {
        self.fsm_state = fsm.to_string();
        self.status_text = text.to_string();
    }

    pub fn apply_profile(&mut self, p: FarmProfile) {
        self.profile = p;
    }

    pub fn sync_account_config(&mut self, role: i32, done_date: String, done_count: i32, cancel_count: i32) {
        let nr = role.clamp(ROLE_QUEST, ROLE_CLONE);
        if nr != self.role {
            self.role = nr;
            self.leave_quest();
            self.state = DailyState::Idle;
            self.helper_ready = false;
        }
        self.done_day = done_date;
        if done_count > self.done_count {
            self.done_count = done_count;
        }
        if cancel_count > self.cancel_count {
            self.cancel_count = cancel_count;
        }
        if self.done_day.is_empty() && self.state == DailyState::DayDone {
            self.state = DailyState::Idle;
        }
    }

    pub fn set_dispatch(&mut self, peer: String, clients: String) {
        self.dispatch_peer = peer;
        self.dispatch_clients = clients;
    }

    pub fn request_switch_zone(&mut self, zone_id: Option<i8>) {
        if let Some(z) = zone_id {
            self.pending_zone_switch = Some(z);
        } else {
            self.waiting_mob_zone_switch = true;
        }
    }

    pub fn submit_captcha_answer(&mut self, ans: String) {
        if !ans.trim().is_empty() {
            self.pending_captcha_answer = Some(ans.trim().to_string());
        }
    }

    pub fn need_role(&self) -> &'static str {
        if self.role != ROLE_QUEST || self.state != DailyState::DoQuest {
            return "";
        }
        if self.quest_kind == QuestKind::Gold && self.profile.daily_gold_way == 1 && !self.fallback_self && !self.farm_gold {
            return "gold";
        }
        if self.quest_kind == QuestKind::Kill {
            return "kill";
        }
        ""
    }

    pub fn spot_tag(&self) -> String {
        if self.role != ROLE_QUEST && self.helper_ready && self.helper_map >= 0 && self.helper_zone >= 0 {
            format!("{}|{}", self.helper_map, self.helper_zone)
        } else {
            String::new()
        }
    }

    pub fn hits_per_min(&self, now_ms: i64) -> usize {
        self.hit_window_ms
            .iter()
            .filter(|&&ts| now_ms - ts <= 60_000)
            .count()
    }

    pub(super) fn record_hit(&mut self, st: &mut SessionState, now_ms: i64, target: &str, skill: &str) {
        st.total_hits = st.total_hits.saturating_add(1);
        self.hit_window_ms.push_back(now_ms);
        while let Some(&front) = self.hit_window_ms.front() {
            if now_ms - front > 60_000 {
                self.hit_window_ms.pop_front();
            } else {
                break;
            }
        }
        if !target.is_empty() {
            self.target_mob = target.to_string();
        }
        if !skill.is_empty() {
            self.active_skill = skill.to_string();
        }
    }

    fn next_rand_zone(&mut self) -> i8 {
        self.rng_seed = self.rng_seed.wrapping_mul(6364136223846793005).wrapping_add(1442695040888963407);
        (2 + ((self.rng_seed >> 33) % 13)) as i8
    }

    fn log_daily(&mut self, msg: impl Into<String>) {
        let s = msg.into();
        if s.is_empty() || s == self.last_log {
            return;
        }
        self.last_log = s.clone();
        self.pending_events.push(BotEvent { kind: "daily_log".into(), message: s });
    }

    pub fn tick(
        &mut self,
        st: &mut SessionState,
        world: &Arc<SharedWorld>,
        graph: &Arc<MapGraph>,
        now_ms: i64,
    ) -> Vec<Packet> {
        let mut out = Vec::new();
        if self.paused {
            self.set_state("PAUSED", "Tạm dừng");
            return out;
        }
        if !st.is_in_world_session() {
            self.set_state("LOGIN", "Đang vào game...");
            return out;
        }
        if st.transport_pending {
            let rem = ((st.transport_ready_at_ms - now_ms).max(0) + 999) / 1000;
            self.set_state("TRAVEL", &format!("Đang bay tàu vũ trụ ({}s)...", rem));
            return out;
        }
        if st.is_loading_map {
            // Keep TRAVEL/QUEST status during brief map transition (no [LOGIN] flicker).
            return out;
        }

        // Send pending captcha answer character by character (150ms spacing)
        if let Some(ans) = self.pending_captcha_answer.clone() {
            if now_ms - self.captcha_char_at >= 160 {
                let mut chars = ans.chars();
                if let Some(ch) = chars.next() {
                    self.captcha_char_at = now_ms;
                    out.push(tx::mob_captcha_char(ch));
                    let rest: String = chars.collect();
                    self.pending_captcha_answer = if rest.is_empty() { None } else { Some(rest) };
                } else {
                    self.pending_captcha_answer = None;
                }
            }
        }

        if let Some(z) = self.pending_zone_switch.take() {
            out.push(tx::request_change_zone(z));
            return out;
        }

        // Drain server texts & handle zone list replies
        self.drain_texts(st, world, now_ms, &mut out);
        self.handle_zone_list(st, &mut out);

        if !self.profile.daily_enabled {
            self.set_state("IDLE", "Chưa bật Auto Bò Mộng");
            return out;
        }

        if self.role != ROLE_QUEST {
            self.tick_helper(st, world, graph, now_ms, &mut out);
            return out;
        }

        self.helper_ready = false;
        let today = helpers::today_ymd();
        if !self.done_day.is_empty() && self.done_day == today {
            self.state = DailyState::DayDone;
            self.set_state("DONE", &format!("Hết NV Bò Mộng hôm nay ({} xong)", self.done_count));
            return out;
        } else if !self.done_day.is_empty() && self.done_day != today {
            self.done_day.clear();
            self.done_count = 0;
            self.cancel_count = 0;
            if self.state == DailyState::DayDone {
                self.state = DailyState::Idle;
            }
        }

        if self.handle_death(st, now_ms, &mut out) || self.is_resting_lag(now_ms) {
            return out;
        }
        let is_self_drop_gold = self.state == DailyState::DoQuest
            && self.quest_kind == QuestKind::Gold
            && !self.farm_gold
            && (self.profile.daily_gold_way == 0 || self.fallback_self)
            && st.map_id == self.spot_map;
        self.consume_bean(st, world, now_ms, is_self_drop_gold, &mut out);

        if now_ms < self.backoff_until {
            let rem = (self.backoff_until - now_ms + 999) / 1000;
            self.set_state("BUFF", &format!("Chờ nhịp an toàn {}s...", rem));
            return out;
        }

        if self.nav.is_busy() {
            out.extend(self.nav.tick(st, graph, world, now_ms));
            let nav_logs: Vec<String> = self.nav.pending_logs.drain(..).collect();
            for line in nav_logs {
                self.log_daily(line);
            }
            self.set_state("TRAVEL", &format!("Bay tới Map {}", self.nav.target_map.unwrap_or(0)));
            return out;
        }
        if self.nav.last_fail_ms > self.last_nav_fail_seen_ms {
            self.last_nav_fail_seen_ms = self.nav.last_fail_ms;
            if self.state == DailyState::DoQuest && self.nav.last_fail_goal == Some(self.q_map) {
                self.nav_fail_count += 1;
                if self.nav_fail_count >= 2 {
                    self.nav_fail_count = 0;
                    let qm = self.q_map;
                    self.cancel_quest(now_ms, &format!("không đi tới được Map {}", qm));
                    return out;
                }
            }
        }

        self.check_npc_stuck(st, now_ms);

        match self.state {
            DailyState::Idle => self.start_talk(NpcGoal::Accept, now_ms),
            DailyState::Npc => self.talk_bo_mong(st, world, graph, now_ms, &mut out),
            DailyState::Wait => self.wait_quest_text(now_ms),
            DailyState::DoQuest => self.do_current_quest(st, world, graph, now_ms, &mut out),
            DailyState::DayDone => self.set_state("DONE", "Hết NV hôm nay"),
        }
        out
    }
}
