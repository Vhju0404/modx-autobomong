use std::sync::Arc;
use std::time::{Duration, Instant};

use tokio::sync::oneshot;
use tokio::time::sleep;

use crate::bot::fsm::{BotEvent, BotFsm};
use crate::bot::profile::FarmProfile;
use crate::ipc::HubBridge;
use crate::proto::{rx, tx};
use crate::proxy::random_session_id;
pub use crate::session_conn::{
    apply_server_cmd, connect_backoff_duration, wait_world_warmup,
    ActiveSessionGuard, LiveConn, ServerEndpoint, SessionConfig, SessionOutcome,
};
use crate::state::{ScreenPhase, SessionState};
use crate::text::{
    classify_create_char_dialog, generate_clean_char_name, CreateCharDialogAction, HAIR_IDS,
};
use crate::world::graph::MapGraph;
use crate::world::shared::SharedWorld;

/// Bench / probe helper: connect -> login -> optional KYC -> optional CreateChar -> hold in world.
pub async fn run_to_world(cfg: &SessionConfig, world: Arc<SharedWorld>, verbose: bool) -> SessionOutcome {
    let graph = Arc::new(MapGraph::nro_default());
    let prof = FarmProfile::default();
    run_session_inner(cfg, world, graph, prof, None, verbose, false).await
}

/// Full 24/7 farming session: login + KYC + CreateChar + BotFsm + QLTK Hub IPC bridge.
pub async fn run_farm_session(
    cfg: &SessionConfig,
    world: Arc<SharedWorld>,
    graph: Arc<MapGraph>,
    profile: FarmProfile,
    stop_rx: Option<oneshot::Receiver<()>>,
    verbose: bool,
) -> SessionOutcome {
    run_session_inner(cfg, world, graph, profile, stop_rx, verbose, true).await
}

async fn run_session_inner(
    cfg: &SessionConfig,
    world: Arc<SharedWorld>,
    graph: Arc<MapGraph>,
    profile: FarmProfile,
    mut stop_rx: Option<oneshot::Receiver<()>>,
    verbose: bool,
    farm_enabled: bool,
) -> SessionOutcome {
    let (_session_guard, session_rank) = ActiveSessionGuard::acquire();
    let start_epoch = Instant::now();
    let now_ms = || start_epoch.elapsed().as_millis() as i64;

    if session_rank > 1 && !wait_world_warmup(&world, &mut stop_rx).await {
        return SessionOutcome::StoppedByControl;
    }

    let mut bridge = if cfg.hub_port > 0 {
        Some(HubBridge::connect(cfg.hub_port, cfg.account_id.clone(), cfg.cred.username.clone()))
    } else {
        None
    };

    let mut fsm = BotFsm::new(profile);
    fsm.account_id = cfg.account_id.clone();
    fsm.server_host = cfg.server.host.clone();
    fsm.override_map_id = cfg.override_map_id;
    fsm.override_zone_mode = cfg.override_zone_mode.clone();
    fsm.override_zone_id = cfg.override_zone_id;

    let mut sticky_sid = if cfg.base_proxy.is_sticky_template() {
        random_session_id()
    } else {
        String::new()
    };

    let mut created_new = false;
    let mut kyc_filled = false;
    let mut create_attempts: u32 = 0;
    let mut conn_err_streak: u32 = 0;
    let mut last_login_hb_at = Instant::now() - Duration::from_secs(30);
    let max_attempts: u32 = if farm_enabled && cfg.farm_max_secs == 0 { u32::MAX } else { 8 };
    let mut attempt: u32 = 0;

    while attempt < max_attempts {
        attempt += 1;
        if let Some(rx_s) = stop_rx.as_mut() {
            if rx_s.try_recv().is_ok() {
                return SessionOutcome::StoppedByControl;
            }
        }
        if farm_enabled && cfg.farm_max_secs > 0 && start_epoch.elapsed().as_secs() >= cfg.farm_max_secs {
            return SessionOutcome::StoppedByControl;
        }

        let active_proxy = if sticky_sid.is_empty() {
            cfg.base_proxy.clone()
        } else {
            cfg.base_proxy.with_session_id(&sticky_sid)
        };
        let _proxy_label = active_proxy.masked_label();
        fsm.set_state("CONNECTING", &format!("Kết nối {}:{}...", cfg.server.host, cfg.server.port));
        if last_login_hb_at.elapsed() >= Duration::from_secs(10) {
            last_login_hb_at = Instant::now();
            if let Some(b) = bridge.as_ref() {
                b.send_telemetry(&SessionState::default(), &fsm, &world, now_ms());
            }
        }

        let connect_res = if let Some(rx_s) = stop_rx.as_mut() {
            tokio::select! {
                _ = rx_s => return SessionOutcome::StoppedByControl,
                r = LiveConn::connect_and_handshake(&active_proxy, &cfg.server, &world.info_blob) => r,
            }
        } else {
            LiveConn::connect_and_handshake(&active_proxy, &cfg.server, &world.info_blob).await
        };
        let mut conn = match connect_res {
            Ok(c) => {
                conn_err_streak = 0;
                c
            }
            Err(e) => {
                if verbose {
                    println!("[{}] connect err: {}", cfg.cred.username, e);
                }
                if cfg.base_proxy.is_sticky_template() {
                    sticky_sid = random_session_id();
                }
                let wait_dur = connect_backoff_duration(conn_err_streak);
                conn_err_streak = conn_err_streak.saturating_add(1);
                if last_login_hb_at.elapsed() >= Duration::from_secs(10) {
                    last_login_hb_at = Instant::now();
                    let short = format!("Chờ proxy ({}, thử lại {}s)", e.kind(), wait_dur.as_secs());
                    fsm.set_state("CONNECTING", &short);
                    if let Some(b) = bridge.as_ref() {
                        b.send_telemetry(&SessionState::default(), &fsm, &world, now_ms());
                    }
                }
                sleep(wait_dur).await;
                continue;
            }
        };

        let mut st = SessionState::default();
        fsm.nav.cancel();
        st.phase = ScreenPhase::Handshake;
        st.key_ready = true;
        let connected_at = Instant::now();
        let mut last_rx_at = Instant::now();
        let mut login_sent = false;
        let mut kyc_sent_at: Option<Instant> = None;
        let mut create_sent_at: Option<Instant> = None;
        let mut choose_sent = false;
        let mut need_reconnect_delay: Option<Duration> = None;
        let mut rotate_sticky_on_reconnect = false;
        let mut last_tick_at = Instant::now();
        let mut last_tele_at = Instant::now();
        let mut last_log_at = Instant::now();
        let mut last_map_id: u16 = u16::MAX;
        let mut world_entered_at: Option<Instant> = None;

        loop {
            if let Some(rx_s) = stop_rx.as_mut() {
                if rx_s.try_recv().is_ok() {
                    conn.shutdown().await;
                    return SessionOutcome::StoppedByControl;
                }
            }
            if farm_enabled && cfg.farm_max_secs > 0 && start_epoch.elapsed().as_secs() >= cfg.farm_max_secs {
                let out = SessionOutcome::InWorld {
                    char_name: st.char_name.clone(),
                    gender: st.gender,
                    map_id: st.map_id,
                    zone_id: st.zone_id,
                    power: st.power,
                    task_id: st.task.task_id,
                    task_index: st.task.index,
                    created_new,
                    kyc_filled,
                };
                conn.shutdown().await;
                return out;
            }

            if let Some(b) = bridge.as_mut() {
                let mut cmds = Vec::new();
                while let Some(cmd) = b.try_recv() {
                    cmds.push(cmd);
                }
                for cmd in cmds {
                    if apply_server_cmd(cmd, &mut fsm, Some(b)) {
                        conn.shutdown().await;
                        return SessionOutcome::StoppedByControl;
                    }
                }
            }

            match conn.recv_timeout(Duration::from_millis(65)).await {
                Ok(Some(pkt)) => {
                    last_rx_at = Instant::now();
                    let replies = rx::handle_packet(&pkt, &mut st, &world, now_ms());
                    if !replies.is_empty() && conn.send_all(&replies).await.is_err() {
                        need_reconnect_delay = Some(Duration::from_secs(4));
                        break;
                    }
                    for _ in 0..32 {
                        match conn.recv_timeout(Duration::from_millis(1)).await {
                            Ok(Some(p2)) => {
                                last_rx_at = Instant::now();
                                let r2 = rx::handle_packet(&p2, &mut st, &world, now_ms());
                                if !r2.is_empty() && conn.send_all(&r2).await.is_err() {
                                    need_reconnect_delay = Some(Duration::from_secs(4));
                                    break;
                                }
                            }
                            Ok(None) => break,
                            Err(_) => {
                                need_reconnect_delay = Some(Duration::from_secs(5));
                                break;
                            }
                        }
                    }
                    if need_reconnect_delay.is_some() {
                        break;
                    }
                }
                Ok(None) => {}
                Err(e) => {
                    if verbose {
                        println!("[{}] socket closed: {}", cfg.cred.username, e);
                    }
                    need_reconnect_delay = Some(Duration::from_secs(if kyc_sent_at.is_some() { 7 } else { 5 }));
                    break;
                }
            }

            if st.transport_pending {
                let tnow = now_ms();
                if !st.transport_sent && tnow >= st.transport_ready_at_ms {
                    st.transport_sent = true;
                    last_rx_at = Instant::now();
                    if conn.send(&tx::transport_now()).await.is_err() {
                        need_reconnect_delay = Some(Duration::from_secs(4));
                        break;
                    }
                    fsm.set_state("TRAVEL", "Đang hạ cánh tàu vũ trụ...");
                    if let Some(b) = bridge.as_ref() {
                        b.send_telemetry(&st, &fsm, &world, tnow);
                    }
                } else if !st.transport_sent {
                    last_rx_at = Instant::now();
                    if last_login_hb_at.elapsed() >= Duration::from_secs(2) {
                        last_login_hb_at = Instant::now();
                        let rem = ((st.transport_ready_at_ms - tnow).max(0) + 999) / 1000;
                        fsm.set_state("TRAVEL", &format!("Đang bay tàu vũ trụ ({}s)...", rem));
                        if let Some(b) = bridge.as_ref() {
                            b.send_telemetry(&st, &fsm, &world, tnow);
                        }
                    }
                }
            }

            if st.phase != ScreenPhase::InWorld && (!st.transport_pending || st.transport_sent) && last_rx_at.elapsed() >= Duration::from_secs(18) {
                let msg = format!(
                    "Quá 18s chưa vào map (phase={:?}, cmd={}) -> kết nối lại",
                    st.phase, st.last_rx_cmd
                );
                fsm.set_state("LOGIN", &msg);
                if let Some(b) = bridge.as_ref() {
                    b.send_event(&BotEvent { kind: "login_status".into(), message: msg });
                }
                rotate_sticky_on_reconnect = true;
                need_reconnect_delay = Some(Duration::from_secs(2));
                break;
            }

            if !login_sent && (st.client_info_ok || connected_at.elapsed() >= Duration::from_secs(3)) {
                if conn.send(&tx::login(&cfg.cred.username, &cfg.cred.password)).await.is_err() {
                    need_reconnect_delay = Some(Duration::from_secs(4));
                    break;
                }
                login_sent = true;
                st.phase = ScreenPhase::LoggingIn;
                fsm.set_state("LOGIN", "Đang đăng nhập...");
                if let Some(b) = bridge.as_ref() {
                    b.send_event(&BotEvent { kind: "login_heartbeat".into(), message: "Đang đăng nhập...".into() });
                }
                last_login_hb_at = Instant::now();
            }

            if st.phase != ScreenPhase::InWorld && !st.transport_pending && last_login_hb_at.elapsed() >= Duration::from_secs(5) {
                last_login_hb_at = Instant::now();
                if let Some(b) = bridge.as_ref() {
                    b.send_event(&BotEvent { kind: "login_heartbeat".into(), message: fsm.status_text.clone() });
                }
            }

            if st.phase != ScreenPhase::InWorld {
                // Only `cmd -26` modal dialogs interrupt login; `cmd -25`/info banners (e.g. "Nhận ngẫu nhiên bùa 1h...") are welcome notices!
                let dialogs: Vec<String> = st.pending_dialog_queue.drain(..).collect();
                let infos: Vec<String> = st.pending_info_queue.drain(..).collect();
                for notice in dialogs.into_iter().chain(infos.into_iter().filter(|s| {
                    let fi = crate::text::fold_vi(s);
                    fi.contains("baotri") || fi.contains("tamkhoa") || fi.contains("xincho") || fi.contains("vuilongcho")
                })) {
                    let f = crate::text::fold_vi(&notice);
                    if st.phase == ScreenPhase::RegisterKyc && kyc_sent_at.is_some() {
                        continue;
                    }
                    let short_notice: String = notice.replace(['\r', '\n'], " ").trim().chars().take(120).collect();
                    let is_wait_notice = f.contains("tamkhoa")
                        || f.contains("xincho")
                        || f.contains("vuilongcho")
                        || f.contains("vuilongdoi")
                        || f.contains("thulai")
                        || f.contains("dangonline")
                        || f.contains("dangdangnhap")
                        || f.contains("quanhieu")
                        || f.contains("dangnhapquanhanh")
                        || (f.contains("giay") && (f.contains("cho") || f.contains("doi") || f.contains("sau")));
                    if is_wait_notice {
                        let wait_s = crate::text::parse_wait_seconds(&notice, 32);
                        let msg = format!("{} (chờ {}s)", short_notice, wait_s);
                        fsm.set_state("LOGIN", &msg);
                        if let Some(b) = bridge.as_ref() {
                            b.send_event(&BotEvent { kind: "login_status".into(), message: msg });
                        }
                        need_reconnect_delay = Some(Duration::from_secs(wait_s));
                        break;
                    }
                    match classify_create_char_dialog(&notice) {
                        CreateCharDialogAction::FatalAuth => {
                            fsm.set_state("ERROR", &notice);
                            if let Some(b) = bridge.as_ref() {
                                b.send_telemetry(&st, &fsm, &world, now_ms());
                                b.send_event(&BotEvent { kind: "fatal_error".into(), message: notice.clone() });
                            }
                            conn.shutdown().await;
                            return SessionOutcome::FatalAuth(notice);
                        }
                        CreateCharDialogAction::Maintenance => {
                            if let Some(b) = bridge.as_ref() {
                                b.send_event(&BotEvent { kind: "server_maintenance".into(), message: notice.clone() });
                            }
                            conn.shutdown().await;
                            return SessionOutcome::Maintenance(notice);
                        }
                        CreateCharDialogAction::IpLimitReopen => {
                            if let Some(b) = bridge.as_ref() {
                                b.send_event(&BotEvent { kind: "login_status".into(), message: notice.clone() });
                            }
                            if cfg.base_proxy.is_sticky_template() {
                                rotate_sticky_on_reconnect = true;
                                need_reconnect_delay = Some(Duration::from_secs(6));
                                break;
                            } else {
                                conn.shutdown().await;
                                return SessionOutcome::Error(format!("IP limit: {}", notice));
                            }
                        }
                        CreateCharDialogAction::DataSyncReopen => {
                            let msg = format!("{} (chờ 18s)", if short_notice.is_empty() { "Đồng bộ dữ liệu" } else { &short_notice });
                            fsm.set_state("LOGIN", &msg);
                            if let Some(b) = bridge.as_ref() {
                                b.send_event(&BotEvent { kind: "login_status".into(), message: msg });
                            }
                            need_reconnect_delay = Some(Duration::from_secs(18));
                            break;
                        }
                        CreateCharDialogAction::RetryName => {
                            if st.phase == ScreenPhase::CreateChar {
                                create_sent_at = Some(Instant::now() - Duration::from_secs(33));
                            } else if !short_notice.is_empty() {
                                let msg = format!("Server: {}", short_notice);
                                fsm.set_state("LOGIN", &msg);
                                if let Some(b) = bridge.as_ref() {
                                    b.send_event(&BotEvent { kind: "login_status".into(), message: msg });
                                }
                            }
                        }
                        CreateCharDialogAction::Ignore => {}
                    }
                }
                if need_reconnect_delay.is_some() {
                    break;
                }
            }

            match st.phase {
                ScreenPhase::RegisterKyc => {
                    if kyc_sent_at.is_none() {
                        sleep(Duration::from_millis(650)).await;
                        let _ = conn.send(&tx::kyc_char_info()).await;
                        kyc_sent_at = Some(Instant::now());
                        kyc_filled = true;
                    } else if kyc_sent_at.unwrap().elapsed() >= Duration::from_secs(8) {
                        need_reconnect_delay = Some(Duration::from_secs(6));
                        break;
                    }
                }
                ScreenPhase::CreateChar => {
                    let due = create_sent_at.map(|t| t.elapsed() >= Duration::from_secs(35)).unwrap_or(true);
                    if due {
                        create_attempts += 1;
                        if create_attempts > 5 {
                            rotate_sticky_on_reconnect = true;
                            need_reconnect_delay = Some(Duration::from_secs(8));
                            break;
                        }
                        sleep(Duration::from_millis(850)).await;
                        let gender = if (0..=2).contains(&cfg.preferred_gender) {
                            cfg.preferred_gender
                        } else {
                            let h: usize = cfg.cred.username.bytes().map(|b| b as usize).sum();
                            ((h + create_attempts as usize) % 3) as i8
                        };
                        let hair = HAIR_IDS[gender as usize][((create_attempts - 1) % 3) as usize];
                        let cname = generate_clean_char_name(&cfg.char_name_prefix, create_attempts);
                        if conn.send(&tx::create_char(&cname, gender, hair)).await.is_err() {
                            need_reconnect_delay = Some(Duration::from_secs(5));
                            break;
                        }
                        created_new = true;
                        create_sent_at = Some(Instant::now());
                    }
                }
                ScreenPhase::ChooseChar => {
                    if !choose_sent {
                        if let Some((pid, _)) = st.choose_chars.first().cloned() {
                            let _ = conn.send(&tx::finish_update_char(pid)).await;
                            choose_sent = true;
                        }
                    }
                }
                ScreenPhase::InWorld => {
                    if world_entered_at.is_none() {
                        world_entered_at = Some(Instant::now());
                        if cfg.skip_if_exists && !created_new {
                            let out = SessionOutcome::AlreadyHasChar {
                                char_name: st.char_name.clone(),
                                map_id: st.map_id,
                            };
                            conn.shutdown().await;
                            return out;
                        }
                    }
                    if st.map_id != last_map_id && !st.is_loading_map {
                        last_map_id = st.map_id;
                        fsm.nav.on_map_loaded(st.map_id, now_ms());
                        if verbose {
                            println!("[{}] MAP {} '{}' ({},{})", cfg.cred.username, st.map_id, st.map_name, st.cx, st.cy);
                        }
                    }
                    if !farm_enabled {
                        if world_entered_at.unwrap().elapsed().as_secs() >= cfg.hold_in_world_secs {
                            let out = SessionOutcome::InWorld {
                                char_name: st.char_name.clone(),
                                gender: st.gender,
                                map_id: st.map_id,
                                zone_id: st.zone_id,
                                power: st.power,
                                task_id: st.task.task_id,
                                task_index: st.task.index,
                                created_new,
                                kyc_filled,
                            };
                            conn.shutdown().await;
                            return out;
                        }
                        continue;
                    }
                    if last_tick_at.elapsed() >= Duration::from_millis(65) {
                        last_tick_at = Instant::now();
                        let tms = now_ms();
                        let pkts = fsm.tick(&mut st, &world, &graph, tms);
                        if !pkts.is_empty() && conn.send_all(&pkts).await.is_err() {
                            need_reconnect_delay = Some(Duration::from_secs(5));
                            break;
                        }
                        if let Some(b) = bridge.as_ref() {
                            if let Some(cap) = st.captcha.take() {
                                if !cap.png_bytes.is_empty() {
                                    b.send_captcha(&format!("cap_{}", tms), &cap.png_bytes, &cap.challenge);
                                }
                            }
                            for ev in fsm.pending_events.drain(..) {
                                b.send_event(&ev);
                            }
                        } else {
                            st.captcha = None;
                            fsm.pending_events.clear();
                        }
                        if fsm.should_exit {
                            conn.shutdown().await;
                            return SessionOutcome::StoppedByControl;
                        }
                    }
                    if last_tele_at.elapsed() >= Duration::from_millis(700) && !st.is_loading_map {
                        last_tele_at = Instant::now();
                        if let Some(b) = bridge.as_ref() {
                            b.send_telemetry(&st, &fsm, &world, now_ms());
                        }
                    }
                    if verbose && last_log_at.elapsed() >= Duration::from_secs(4) {
                        last_log_at = Instant::now();
                        println!(
                            "[{}] {} | map={} K{} ({},{}) | SM={} | [{}] {}",
                            cfg.cred.username, st.char_name, st.map_id, st.zone_id, st.cx, st.cy,
                            st.power, fsm.fsm_state, fsm.status_text
                        );
                    }
                }
                _ => {}
            }
        }

        conn.shutdown().await;
        if rotate_sticky_on_reconnect && cfg.base_proxy.is_sticky_template() {
            sticky_sid = random_session_id();
        }
        let wait_dur = need_reconnect_delay.unwrap_or(Duration::from_secs(5));
        let wait_until = Instant::now() + wait_dur;
        while Instant::now() < wait_until {
            if let Some(rx_s) = stop_rx.as_mut() {
                if rx_s.try_recv().is_ok() {
                    return SessionOutcome::StoppedByControl;
                }
            }
            if let Some(b) = bridge.as_mut() {
                let mut cmds = Vec::new();
                while let Some(cmd) = b.try_recv() {
                    cmds.push(cmd);
                }
                for cmd in cmds {
                    if apply_server_cmd(cmd, &mut fsm, Some(b)) {
                        return SessionOutcome::StoppedByControl;
                    }
                }
                if last_login_hb_at.elapsed() >= Duration::from_secs(4) {
                    last_login_hb_at = Instant::now();
                    let rem = wait_until.saturating_duration_since(Instant::now()).as_secs().max(1);
                    let msg = format!("Chờ đăng nhập lại ({}s)...", rem);
                    fsm.set_state("LOGIN", &msg);
                    b.send_event(&BotEvent { kind: "login_heartbeat".into(), message: msg });
                }
            }
            let step = wait_until.saturating_duration_since(Instant::now()).min(Duration::from_millis(500));
            if step.is_zero() {
                break;
            }
            sleep(step).await;
        }
    }

    SessionOutcome::Error("exhausted attempts".into())
}
