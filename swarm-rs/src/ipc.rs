use std::sync::Arc;
use std::time::Duration;

use serde::{Deserialize, Serialize};
use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader};
use tokio::net::TcpStream;
use tokio::sync::mpsc;
use tokio::time::sleep;

use crate::bot::fsm::{BotEvent, BotFsm};
use crate::bot::profile::FarmProfile;
use crate::state::SessionState;
use crate::world::shared::SharedWorld;

const BRAND_TITLE: &str = "MOD X";
const BRAND_TEAM: &str = "H TEAM";
const BRAND_KEY: &str = "HX9#2026!HTEAM@MODX";

pub fn compute_session_sig(account_id: &str) -> String {
    let s = format!("{}:{}:{}:C:{}", BRAND_TITLE, BRAND_TEAM, BRAND_KEY, account_id.trim());
    let mut h: u64 = 14695981039346656037u64;
    for b in s.as_bytes() {
        h ^= *b as u64;
        h = h.wrapping_mul(1099511628211u64);
    }
    format!("{:016x}", h)
}

#[derive(Debug, Clone)]
pub enum HubCommand {
    ProfileUpdate(FarmProfile),
    DailyAccountSync { role: i32, done_date: String, done_count: i32, cancel_count: i32 },
    DailyDispatch { peer: String, clients: String },
    SwitchZone(Option<i8>),
    Pause,
    Resume,
    CaptchaAnswer(String),
    Exit,
}

#[derive(Deserialize)]
struct RawServerCmd {
    cmd: String,
    #[serde(default)]
    data: serde_json::Value,
}

#[derive(Serialize)]
struct HelloMsg<'a> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    pid: u32,
    sig: String,
}

#[derive(Serialize)]
struct TelemetryWrap<'a> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    payload: TelemetryBody<'a>,
}

#[derive(Serialize)]
struct TelemetryBody<'a> {
    char_id: i32,
    char_name: &'a str,
    gender: i8,
    map_id: u16,
    map_name: &'a str,
    zone_id: i8,
    zone_players: usize,
    zone_max: i32,
    cx: i16,
    cy: i16,
    hp: i64,
    hp_max: i64,
    mp: i64,
    mp_max: i64,
    power: i64,
    gold: i64,
    gem: i32,
    gem_lock: i32,
    bag_used: usize,
    bag_max: usize,
    box_used: usize,
    box_max: usize,
    fsm_state: &'a str,
    status_text: &'a str,
    hits_per_min: usize,
    total_hits: u64,
    target_mob: &'a str,
    active_skill: &'a str,
    paused: bool,
    black_screen: bool,
    daily_role: i32,
    daily_type: &'a str,
    daily_quest: &'a str,
    daily_need: &'a str,
    daily_ready: bool,
    daily_spot: String,
    daily_done_count: i32,
    daily_cancel_count: i32,
    daily_done_day: &'a str,
    daily_prog_done: i64,
    daily_prog_need: i64,
    daily_peer: &'a str,
    daily_clients: &'a str,
}

#[derive(Serialize)]
struct EventWrap<'a> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    payload: EventBody<'a>,
}

#[derive(Serialize)]
struct EventBody<'a> {
    kind: &'a str,
    message: &'a str,
}

#[derive(Serialize)]
struct CaptchaWrap<'a> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    payload: CaptchaBody<'a>,
}

#[derive(Serialize)]
struct CaptchaBody<'a> {
    request_id: &'a str,
    image_b64: String,
    hint: &'a str,
}

pub struct HubBridge {
    account_id: String,
    username: String,
    tx_out: mpsc::UnboundedSender<String>,
    rx_in: mpsc::UnboundedReceiver<HubCommand>,
}

impl HubBridge {
    pub fn connect(port: u16, account_id: String, username: String) -> Self {
        let (tx_out, mut rx_out) = mpsc::unbounded_channel::<String>();
        let (tx_in, rx_in) = mpsc::unbounded_channel::<HubCommand>();
        let aid = account_id.clone();
        let usr = username.clone();

        tokio::spawn(async move {
            loop {
                if rx_out.is_closed() || tx_in.is_closed() {
                    return;
                }
                let addr = format!("127.0.0.1:{}", port);
                let Ok(stream) = TcpStream::connect(&addr).await else {
                    if rx_out.is_closed() || tx_in.is_closed() {
                        return;
                    }
                    sleep(Duration::from_secs(2)).await;
                    continue;
                };
                if rx_out.is_closed() || tx_in.is_closed() {
                    return;
                }
                let _ = stream.set_nodelay(true);
                let (r_half, mut w_half) = stream.into_split();

                let hello = HelloMsg {
                    msg_type: "hello",
                    account_id: &aid,
                    username: &usr,
                    pid: std::process::id(),
                    sig: compute_session_sig(&aid),
                };
                if let Ok(mut line) = serde_json::to_string(&hello) {
                    line.push('\n');
                    if w_half.write_all(line.as_bytes()).await.is_err() {
                        sleep(Duration::from_secs(2)).await;
                        continue;
                    }
                }

                let mut lines = BufReader::new(r_half).lines();
                loop {
                    tokio::select! {
                        out_opt = rx_out.recv() => {
                            let Some(mut msg) = out_opt else { return; };
                            msg.push('\n');
                            if w_half.write_all(msg.as_bytes()).await.is_err() {
                                break;
                            }
                        }
                        in_res = lines.next_line() => {
                            match in_res {
                                Ok(Some(line)) => {
                                    if let Some(cmd) = parse_server_cmd(&line) {
                                        let _ = tx_in.send(cmd);
                                    }
                                }
                                _ => break,
                            }
                        }
                    }
                }
                if rx_out.is_closed() || tx_in.is_closed() {
                    return;
                }
                sleep(Duration::from_secs(2)).await;
            }
        });

        Self { account_id, username, tx_out, rx_in }
    }

    pub fn try_recv(&mut self) -> Option<HubCommand> {
        self.rx_in.try_recv().ok()
    }

    pub fn send_telemetry(&self, st: &SessionState, fsm: &BotFsm, _world: &Arc<SharedWorld>, now_ms: i64) {
        let bag_used = st.bag.iter().filter(|s| s.is_some()).count();
        let box_used = st.box_items.iter().filter(|s| s.is_some()).count();
        let msg = TelemetryWrap {
            msg_type: "telemetry",
            account_id: &self.account_id,
            username: &self.username,
            payload: TelemetryBody {
                char_id: st.char_id,
                char_name: &st.char_name,
                gender: st.gender,
                map_id: st.map_id,
                map_name: &st.map_name,
                zone_id: st.zone_id,
                zone_players: st.others.len() + 1,
                zone_max: 15,
                cx: st.cx,
                cy: st.cy,
                hp: st.hp,
                hp_max: st.hp_max,
                mp: st.mp,
                mp_max: st.mp_max,
                power: st.power,
                gold: st.xu,
                gem: st.luong,
                gem_lock: st.luong_khoa,
                bag_used,
                bag_max: st.bag.len(),
                box_used,
                box_max: st.box_items.len(),
                fsm_state: &fsm.fsm_state,
                status_text: &fsm.status_text,
                hits_per_min: fsm.hits_per_min(now_ms),
                total_hits: st.total_hits,
                target_mob: &fsm.target_mob,
                active_skill: &fsm.active_skill,
                paused: fsm.paused,
                black_screen: true,
                daily_role: fsm.role,
                daily_type: fsm.quest_kind.key(),
                daily_quest: &fsm.quest_summary,
                daily_need: fsm.need_role(),
                daily_ready: fsm.helper_ready,
                daily_spot: fsm.spot_tag(),
                daily_done_count: fsm.done_count,
                daily_cancel_count: fsm.cancel_count,
                daily_done_day: &fsm.done_day,
                daily_prog_done: fsm.prog_done,
                daily_prog_need: fsm.prog_need,
                daily_peer: &fsm.dispatch_peer,
                daily_clients: &fsm.dispatch_clients,
            },
        };
        if let Ok(s) = serde_json::to_string(&msg) {
            let _ = self.tx_out.send(s);
        }
    }

    pub fn send_event(&self, ev: &BotEvent) {
        let msg = EventWrap {
            msg_type: "event",
            account_id: &self.account_id,
            username: &self.username,
            payload: EventBody { kind: &ev.kind, message: &ev.message },
        };
        if let Ok(s) = serde_json::to_string(&msg) {
            let _ = self.tx_out.send(s);
        }
    }

    pub fn send_captcha(&self, request_id: &str, png: &[u8], hint: &str) {
        let msg = CaptchaWrap {
            msg_type: "captcha",
            account_id: &self.account_id,
            username: &self.username,
            payload: CaptchaBody {
                request_id,
                image_b64: b64_encode(png),
                hint,
            },
        };
        if let Ok(s) = serde_json::to_string(&msg) {
            let _ = self.tx_out.send(s);
        }
    }
}

fn parse_server_cmd(line: &str) -> Option<HubCommand> {
    let raw: RawServerCmd = serde_json::from_str(line.trim()).ok()?;
    match raw.cmd.as_str() {
        "profile_update" => serde_json::from_value::<FarmProfile>(raw.data).ok().map(HubCommand::ProfileUpdate),
        "daily_account_sync" => {
            let role = raw.data.get("daily_role").and_then(|v| v.as_i64()).unwrap_or(0) as i32;
            let done_date = raw.data.get("daily_done_date").and_then(|v| v.as_str()).unwrap_or("").to_string();
            let done_count = raw.data.get("daily_done_count").and_then(|v| v.as_i64()).unwrap_or(-1) as i32;
            let cancel_count = raw.data.get("daily_cancel_count").and_then(|v| v.as_i64()).unwrap_or(-1) as i32;
            Some(HubCommand::DailyAccountSync { role, done_date, done_count, cancel_count })
        }
        "daily_dispatch" => {
            let peer = raw.data.get("peer").and_then(|v| v.as_str()).unwrap_or("").to_string();
            let clients = raw.data.get("clients").and_then(|v| v.as_str()).unwrap_or("").to_string();
            Some(HubCommand::DailyDispatch { peer, clients })
        }
        "switch_zone" => {
            let z = raw.data.get("zone_id").and_then(|v| v.as_i64()).map(|v| v as i8);
            Some(HubCommand::SwitchZone(z))
        }
        "pause" => Some(HubCommand::Pause),
        "resume" => Some(HubCommand::Resume),
        "captcha_answer" => {
            let ans = raw.data.get("answer").and_then(|v| v.as_str()).unwrap_or("").to_string();
            Some(HubCommand::CaptchaAnswer(ans))
        }
        "exit" => Some(HubCommand::Exit),
        _ => None,
    }
}

fn b64_encode(input: &[u8]) -> String {
    const TBL: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity((input.len() + 2) / 3 * 4);
    for chunk in input.chunks(3) {
        let b0 = chunk[0] as u32;
        let b1 = if chunk.len() > 1 { chunk[1] as u32 } else { 0 };
        let b2 = if chunk.len() > 2 { chunk[2] as u32 } else { 0 };
        let n = (b0 << 16) | (b1 << 8) | b2;
        out.push(TBL[((n >> 18) & 63) as usize] as char);
        out.push(TBL[((n >> 12) & 63) as usize] as char);
        out.push(if chunk.len() > 1 { TBL[((n >> 6) & 63) as usize] as char } else { '=' });
        out.push(if chunk.len() > 2 { TBL[(n & 63) as usize] as char } else { '=' });
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn session_sig_is_16_hex_and_deterministic() {
        let s1 = compute_session_sig("acc_test_1");
        assert_eq!(s1.len(), 16);
        assert_eq!(s1, compute_session_sig("acc_test_1"));
    }
}
