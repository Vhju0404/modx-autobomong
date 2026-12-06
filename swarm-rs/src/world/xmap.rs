use std::collections::HashMap;

use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::text::fold_vi;
use crate::world::capsule::{CapsuleNav, CapsuleStep};
use crate::world::graph::{EdgeKind, MapGraph, PortalSide, RouteEdge};
use crate::world::pathfind;
use crate::world::shared::{compute_bounded_step_y, compute_safe_step_y, is_air_map, is_offline_map, SharedWorld};

/// Per-session navigation controller mirroring `MapRouter.cs`.
#[derive(Default)]
pub struct Navigator {
    pub target_map: Option<u16>,
    pub route: Vec<RouteEdge>,
    pub step_idx: usize,
    pub step_started_ms: i64,
    pub last_move_ms: i64,
    pub last_change_req_ms: i64,
    pub last_npc_ms: i64,
    pub last_home_chicken_ms: i64,
    pub step_stalls: u8,
    pub replan_count: u8,
    pub portal_probe_mode: u8,
    pub zone_resync_count: u8,
    pub last_zone_resync_ms: i64,
    pub last_fail_ms: i64,
    pub last_fail_goal: Option<u16>,
    pub last_logged_stall_step: u8,
    pub pending_logs: Vec<String>,
    pub capsule: CapsuleNav,
    pub penalties: HashMap<(u16, u16), i64>,
}

impl Navigator {
    pub fn is_busy(&self) -> bool {
        self.target_map.is_some()
    }

    pub fn current_step_to_map(&self) -> Option<u16> {
        self.route.get(self.step_idx).map(|e| e.to_map)
    }

    pub fn goto(&mut self, goal: u16, cur_map: u16) {
        if cur_map == goal {
            self.cancel();
            return;
        }
        if self.target_map == Some(goal) && !self.route.is_empty() {
            return;
        }
        self.target_map = Some(goal);
        self.route.clear();
        self.step_idx = 0;
        self.step_started_ms = 0;
        self.step_stalls = 0;
        self.replan_count = 0;
        self.portal_probe_mode = 0;
        self.zone_resync_count = 0;
        self.last_logged_stall_step = 0;
        self.last_change_req_ms = 0;
        self.capsule.reset();
    }

    pub fn cancel(&mut self) {
        self.target_map = None;
        self.route.clear();
        self.step_idx = 0;
        self.step_started_ms = 0;
        self.step_stalls = 0;
        self.replan_count = 0;
        self.portal_probe_mode = 0;
        self.zone_resync_count = 0;
        self.last_logged_stall_step = 0;
        self.capsule.reset();
    }

    pub fn on_map_loaded(&mut self, map_id: u16, now_ms: i64) {
        self.last_change_req_ms = 0;
        self.step_stalls = 0;
        self.portal_probe_mode = 0;
        self.zone_resync_count = 0;
        self.last_logged_stall_step = 0;
        self.capsule.on_map_changed();
        if self.target_map == Some(map_id) {
            self.cancel();
            return;
        }
        if let Some(edge) = self.route.get(self.step_idx) {
            if edge.to_map == map_id {
                self.step_idx += 1;
                self.step_started_ms = now_ms;
                return;
            }
        }
        self.route.clear();
        self.step_idx = 0;
        self.step_started_ms = now_ms;
    }

    pub fn penalize_current_edge(&mut self, cur_map: u16, now_ms: i64, dur_ms: i64) {
        if let Some(edge) = self.route.get(self.step_idx) {
            if edge.from_map == cur_map {
                self.penalties.insert((edge.from_map, edge.to_map), now_ms + dur_ms);
            }
        }
        self.route.clear();
        self.step_idx = 0;
        self.step_started_ms = now_ms;
    }

    pub fn tick(
        &mut self,
        st: &mut SessionState,
        graph: &MapGraph,
        world: &SharedWorld,
        now_ms: i64,
    ) -> Vec<Packet> {
        let mut out = Vec::new();
        let goal = match self.target_map {
            Some(g) => g,
            None => return out,
        };
        if st.map_id == goal {
            self.cancel();
            return out;
        }
        if st.transport_pending {
            self.step_started_ms = now_ms;
            return out;
        }
        if st.is_loading_map || st.is_die || now_ms - st.map_entered_ms < 600 {
            return out;
        }

        if matches!(st.map_id, 21..=23)
            && (st.hp_percent() < 70 || st.mp_percent() < 70)
            && now_ms - self.last_home_chicken_ms >= 1200
        {
            self.last_home_chicken_ms = now_ms;
            out.push(tx::pick_item(-1));
        }

        let need_plan = self.route.is_empty()
            || self.step_idx >= self.route.len()
            || self.route[self.step_idx].from_map != st.map_id;
        if need_plan {
            if let Some(p) = graph.find_path_with_task(st.map_id, goal, st.gender, st.task.task_id, &self.penalties, now_ms) {
                self.route = p;
                self.step_idx = 0;
                self.step_started_ms = now_ms;
                self.step_stalls = 0;
            } else {
                self.route.clear();
                self.step_idx = 0;
            }
        }

        let walk_remain = self.route.len().saturating_sub(self.step_idx);
        match self.capsule.try_step(st, goal, walk_remain, graph, world, &self.penalties, now_ms, &mut out) {
            CapsuleStep::Waiting => return out,
            CapsuleStep::Jumped => {
                self.last_change_req_ms = now_ms;
                self.step_started_ms = now_ms;
                return out;
            }
            CapsuleStep::None => {}
        }

        if self.route.is_empty() || self.step_idx >= self.route.len() {
            self.last_fail_ms = now_ms;
            self.last_fail_goal = Some(goal);
            self.cancel();
            return out;
        }

        let edge = match self.route.get(self.step_idx).cloned() {
            Some(e) => e,
            None => return out,
        };

        if st.reset_point_count >= 12 && edge.kind == EdgeKind::Portal {
            self.pending_logs.push(format!(
                "NAV_RP_LIMIT map={}->{} rp={} me=({},{}) -> phat canh 30s",
                st.map_id, edge.to_map, st.reset_point_count, st.cx, st.cy
            ));
            st.reset_point_count = 0;
            self.penalties.insert((edge.from_map, edge.to_map), now_ms + 30_000);
            self.route.clear();
            self.step_idx = 0;
            self.replan_count = self.replan_count.saturating_add(1);
            if self.replan_count > 3 {
                self.last_fail_ms = now_ms;
                self.last_fail_goal = Some(goal);
                self.cancel();
            }
            return out;
        }

        if self.step_started_ms > 0 && now_ms - self.step_started_ms >= 6000 {
            self.step_stalls = self.step_stalls.saturating_add(1);
            self.step_started_ms = now_ms;
            self.last_change_req_ms = 0;
            if self.step_stalls == 1 && edge.kind == EdgeKind::Portal {
                self.portal_probe_mode = (self.portal_probe_mode + 1) % 3;
                let away_x = if st.cx > 140 { st.cx - 90 } else { st.cx + 90 };
                teleport_to(st, away_x, st.cy, true, &mut out);
                return out;
            }
            if self.step_stalls >= 2 {
                self.portal_probe_mode = (self.portal_probe_mode + 1) % 3;
                if edge.kind == EdgeKind::Portal
                    && !is_offline_map(st.map_id)
                    && self.zone_resync_count < 1
                    && now_ms - self.last_zone_resync_ms >= 15_000
                {
                    self.last_zone_resync_ms = now_ms;
                    self.zone_resync_count += 1;
                    self.step_stalls = 0;
                    let alt = if st.zone_id == 0 { 1 } else { 0 };
                    out.push(tx::request_change_zone(alt));
                    return out;
                }
                self.penalties.insert((edge.from_map, edge.to_map), now_ms + 30_000);
                self.route.clear();
                self.step_idx = 0;
                self.replan_count = self.replan_count.saturating_add(1);
                if self.replan_count > 3 {
                    self.last_fail_ms = now_ms;
                    self.last_fail_goal = Some(goal);
                    self.cancel();
                }
                return out;
            }
        }

        match edge.kind {
            EdgeKind::Portal => self.step_portal(st, &edge, world, now_ms, &mut out),
            EdgeKind::DropCoord => self.step_drop(st, &edge, now_ms, &mut out),
            EdgeKind::NpcMenu => self.step_npc(st, &edge, now_ms, &mut out),
        }
        out
    }

    fn step_portal(
        &mut self,
        st: &mut SessionState,
        edge: &RouteEdge,
        world: &SharedWorld,
        now_ms: i64,
        out: &mut Vec<Packet>,
    ) {
        let dst_name_fold = fold_vi(&world.map_name(edge.to_map));
        let map_w = st.map_grid.as_ref().map(|g| g.pxw()).unwrap_or(1200);

        let mut chosen = None;
        for wp in &st.waypoints {
            if !dst_name_fold.is_empty() && fold_vi(&wp.name).contains(&dst_name_fold) {
                chosen = Some(wp.clone());
                break;
            }
        }
        if chosen.is_none() {
            chosen = match edge.side {
                PortalSide::Left => st.waypoints.iter().min_by_key(|w| w.min_x).cloned(),
                PortalSide::Right => st.waypoints.iter().max_by_key(|w| w.max_x).cloned(),
                PortalSide::Center | PortalSide::Auto => {
                    st.waypoints.iter().find(|w| w.is_enter).or_else(|| st.waypoints.first()).cloned()
                }
            };
        }

        let Some(wp) = chosen else { return };
        let prelim_x = compute_portal_target(
            wp.min_x,
            wp.min_y,
            wp.max_x,
            wp.max_y,
            wp.is_enter,
            wp.is_offline,
            map_w,
            wp.max_y,
            self.portal_probe_mode,
        )
        .0;
        let floor_y = st
            .map_grid
            .as_ref()
            .map(|g| g.find_floor_y(&st.tile_types, prelim_x, wp.max_y))
            .unwrap_or(wp.max_y);
        let (tx, ty) = compute_portal_target(
            wp.min_x,
            wp.min_y,
            wp.max_x,
            wp.max_y,
            wp.is_enter,
            wp.is_offline,
            map_w,
            floor_y,
            self.portal_probe_mode,
        );

        if self.step_stalls >= 1 && self.last_logged_stall_step != self.step_stalls {
            self.last_logged_stall_step = self.step_stalls;
            self.pending_logs.push(format!(
                "NAV_STALL map={}->{} wp=({}..{},{}..{},e={},o={},{}) me=({},{}) dst=({},{}) floor={} m={} rp={}",
                st.map_id,
                edge.to_map,
                wp.min_x,
                wp.max_x,
                wp.min_y,
                wp.max_y,
                wp.is_enter as u8,
                wp.is_offline as u8,
                wp.name,
                st.cx,
                st.cy,
                tx,
                ty,
                floor_y,
                self.portal_probe_mode,
                st.reset_point_count
            ));
        }

        if now_ms - self.last_change_req_ms < 900 {
            return;
        }
        let inside_before = is_inside_wp(st.cx, st.cy, &wp, st.map_id);
        if !inside_before {
            if now_ms - self.last_move_ms < 100 {
                return;
            }
            self.last_move_ms = now_ms;
            if !teleport_to(st, tx, ty, false, out) {
                return;
            }
        } else {
            out.push(tx::char_move(false, st.cx, Some(st.cy)));
            st.cx_send = st.cx;
            st.cy_send = st.cy;
        }
        if is_inside_wp(st.cx, st.cy, &wp, st.map_id) {
            self.last_change_req_ms = now_ms;
            let use_offline = wp.is_offline
                || is_offline_map(edge.to_map)
                || st.is_training_map();
            if use_offline {
                out.push(tx::get_map_offline());
            } else {
                out.push(tx::request_change_map());
            }
        }
    }

    fn step_drop(
        &mut self,
        st: &mut SessionState,
        edge: &RouteEdge,
        now_ms: i64,
        out: &mut Vec<Packet>,
    ) {
        if now_ms - self.last_change_req_ms < 900 {
            return;
        }
        let map_w = st.map_grid.as_ref().map(|g| g.pxw()).unwrap_or(600);
        let map_h = st.map_grid.as_ref().map(|g| g.pxh()).unwrap_or(600);
        let tx = if edge.target_x > 0 { edge.target_x.clamp(24, (map_w - 24).max(24)) } else { map_w / 2 };
        let ty = if is_air_map(st.map_id) && map_h > 48 { map_h - 24 } else { edge.target_y.max(24) };

        if now_ms - self.last_move_ms < 100 {
            return;
        }
        self.last_move_ms = now_ms;
        let arrived = teleport_to(st, tx, ty, false, out);
        if arrived || (is_air_map(st.map_id) && st.cy >= map_h - 48) {
            self.last_change_req_ms = now_ms;
            out.push(tx::request_change_map());
        }
    }

    fn step_npc(
        &mut self,
        st: &mut SessionState,
        edge: &RouteEdge,
        now_ms: i64,
        out: &mut Vec<Packet>,
    ) {
        if let Some(menu) = st.menu.clone() {
            if now_ms - self.last_npc_ms < 380 {
                return;
            }
            self.last_npc_ms = now_ms;
            let mut pick: Option<i8> = None;
            for (idx, opt) in menu.options.iter().enumerate() {
                let fo = fold_vi(opt);
                if edge.menu_hints.iter().any(|h| fo.contains(h)) {
                    pick = Some(idx as i8);
                    break;
                }
            }
            if pick.is_none() && edge.fallback_idx >= 0 && (edge.fallback_idx as usize) < menu.options.len() {
                pick = Some(edge.fallback_idx);
            }
            if let Some(sel) = pick {
                st.menu = None;
                out.push(if menu.use_cmd22 {
                    tx::menu(menu.npc_id as i8, sel, 0)
                } else {
                    tx::confirm_menu(menu.npc_id, sel)
                });
            }
            return;
        }
        if let Some(npc) = st.npcs.iter().find(|n| n.template_id as i16 == edge.npc_id).cloned() {
            if (st.cx - npc.x).abs() > 60 || (st.cy - npc.y).abs() > 60 {
                if now_ms - self.last_move_ms >= 100 {
                    self.last_move_ms = now_ms;
                    teleport_to(st, npc.x, npc.y, true, out);
                }
                return;
            }
            if now_ms - self.last_npc_ms >= 900 {
                self.last_npc_ms = now_ms;
                st.last_opened_npc_id = edge.npc_id;
                out.push(tx::open_menu(edge.npc_id));
            }
        }
    }
}

/// High-speed TeaMobi v250 anti-RESET_POINT teleport:
/// steps `<= 220px` per call (cliff-cleared via `compute_safe_step_y`), returning `false` while in transit;
/// once within `220px`, snaps cleanly to target with 3-shot settle `(x,y)->(x,y+1)->(x,y)` and returns `true`.
pub fn teleport_to(
    st: &mut SessionState,
    dst_x: i16,
    dst_y: i16,
    snap_floor: bool,
    out: &mut Vec<Packet>,
) -> bool {
    const MAX_SAFE_HOP: i16 = 180;
    let max_w = st.map_grid.as_ref().map(|g| (g.pxw() - 2).max(20)).unwrap_or(2000);
    let max_h = st.map_grid.as_ref().map(|g| (g.pxh() - 2).max(20)).unwrap_or(1000);
    let tx = dst_x.clamp(2, max_w);
    let air = is_air_map(st.map_id);
    let ty = if snap_floor && !air {
        st.map_grid
            .as_ref()
            .map(|g| g.find_floor_y(&st.tile_types, tx, dst_y))
            .unwrap_or(dst_y)
            .clamp(2, max_h)
    } else {
        dst_y.clamp(2, max_h)
    };

    let dx = tx - st.cx;
    let dy = ty - st.cy;
    let adx = dx.abs();
    let ady = dy.abs();

    if !air {
        if let Some(grid) = st.map_grid.as_ref() {
            if let Some((bfs_x, bfs_y, bfs_reached)) =
                pathfind::find_next_hop(grid, &st.tile_types, st.cx, st.cy, tx, ty, MAX_SAFE_HOP)
            {
                if !bfs_reached {
                    let nx = bfs_x.clamp(2, max_w);
                    let ny = bfs_y.clamp(2, max_h);
                    st.cdir = if nx >= st.cx { 1 } else { -1 };
                    let y_changed = ny != st.cy;
                    st.cx = nx;
                    st.cy = ny;
                    st.cx_send = nx;
                    st.cy_send = ny;
                    let on_air = grid.tile_type_at_pixel(&st.tile_types, nx, ny) == 0;
                    out.push(tx::char_move(on_air, nx, if y_changed { Some(ny) } else { None }));
                    return false;
                }
            } else if adx > MAX_SAFE_HOP || ady > MAX_SAFE_HOP {
                let nx = (st.cx + dx.clamp(-MAX_SAFE_HOP, MAX_SAFE_HOP)).clamp(2, max_w);
                let raw_ny = (st.cy + dy.clamp(-MAX_SAFE_HOP, MAX_SAFE_HOP)).clamp(2, max_h);
                let mid_x = (st.cx + nx) / 2;
                let surface_y = grid
                    .find_floor_y(&st.tile_types, nx, 24)
                    .min(grid.find_floor_y(&st.tile_types, mid_x, 24));
                let ny = compute_bounded_step_y(st.cy, raw_ny, surface_y, MAX_SAFE_HOP, false, air).clamp(2, max_h);
                st.cdir = if nx >= st.cx { 1 } else { -1 };
                let y_changed = ny != st.cy;
                st.cx = nx;
                st.cy = ny;
                st.cx_send = nx;
                st.cy_send = ny;
                let on_air = grid.tile_type_at_pixel(&st.tile_types, nx, ny) == 0;
                out.push(tx::char_move(on_air, nx, if y_changed { Some(ny) } else { None }));
                return false;
            }
        } else if adx > MAX_SAFE_HOP || ady > MAX_SAFE_HOP {
            let nx = (st.cx + dx.clamp(-MAX_SAFE_HOP, MAX_SAFE_HOP)).clamp(2, max_w);
            let ny = (st.cy + dy.clamp(-MAX_SAFE_HOP, MAX_SAFE_HOP)).clamp(2, max_h);
            st.cdir = if nx >= st.cx { 1 } else { -1 };
            let y_changed = ny != st.cy;
            st.cx = nx;
            st.cy = ny;
            st.cx_send = nx;
            st.cy_send = ny;
            out.push(tx::char_move(false, nx, if y_changed { Some(ny) } else { None }));
            return false;
        }
    } else if adx > MAX_SAFE_HOP || ady > MAX_SAFE_HOP {
        let nx = (st.cx + dx.clamp(-MAX_SAFE_HOP, MAX_SAFE_HOP)).clamp(2, max_w);
        let ny = (st.cy + dy.clamp(-MAX_SAFE_HOP, MAX_SAFE_HOP)).clamp(2, max_h);
        st.cdir = if nx >= st.cx { 1 } else { -1 };
        let y_changed = ny != st.cy;
        st.cx = nx;
        st.cy = ny;
        st.cx_send = nx;
        st.cy_send = ny;
        out.push(tx::char_move(true, nx, if y_changed { Some(ny) } else { None }));
        return false;
    }

    st.cdir = if tx >= st.cx { 1 } else { -1 };
    st.cx = tx;
    st.cy = ty;
    st.cx_send = tx;
    st.cy_send = ty;

    let on_air = st
        .map_grid
        .as_ref()
        .map(|g| g.tile_type_at_pixel(&st.tile_types, tx, ty) == 0)
        .unwrap_or(false);

    if adx >= 80 || ady >= 80 {
        let y_alt = if ty > 2 { ty - 1 } else { (ty + 1).min(max_h) };
        out.push(tx::char_move(on_air, tx, Some(y_alt)));
    }
    out.push(tx::char_move(on_air, tx, Some(ty)));
    true
}

/// Mirror `MapRouter.ComputePortalTarget`: stays inside `[minX..maxX, minY..maxY]`, respects engine
/// `Char.cs:2423` `[10..pxw-10]` bounds, and cycles both X and Y across probe modes (including ceiling portals).
pub fn compute_portal_target(
    min_x: i16,
    min_y: i16,
    max_x: i16,
    max_y: i16,
    is_enter: bool,
    is_offline: bool,
    map_w: i16,
    floor_y: i16,
    probe_mode: u8,
) -> (i16, i16) {
    let mut safe_lo_x = if max_x >= 10 { min_x.max(10) } else { min_x };
    let mut safe_hi_x = if map_w > 20 && min_x <= map_w - 10 {
        max_x.min(map_w - 10)
    } else {
        max_x
    };
    if safe_lo_x > safe_hi_x {
        safe_lo_x = min_x;
        safe_hi_x = max_x;
    }

    let is_left_edge = !is_enter && !is_offline && max_x <= 60;
    let is_right_edge = !is_enter && !is_offline && map_w > 120 && min_x >= map_w - 60;
    let tx = if is_left_edge {
        match probe_mode {
            1 => ((min_x + max_x) / 2).clamp(safe_lo_x, safe_hi_x),
            2 => (min_x + 4).clamp(safe_lo_x, safe_hi_x),
            _ => (max_x - 4).clamp(safe_lo_x, safe_hi_x),
        }
    } else if is_right_edge {
        match probe_mode {
            1 => ((min_x + max_x) / 2).clamp(safe_lo_x, safe_hi_x),
            2 => (max_x - 4).clamp(safe_lo_x, safe_hi_x),
            _ => (min_x + 4).clamp(safe_lo_x, safe_hi_x),
        }
    } else {
        ((min_x + max_x) / 2).clamp(safe_lo_x, safe_hi_x)
    };

    let mid_y = (min_y + max_y) / 2;
    let floor_inside = !is_enter && !is_offline && floor_y >= min_y && floor_y <= max_y;
    let eff_max_y = if floor_inside { floor_y } else { max_y };
    let ty = match probe_mode {
        1 => {
            if eff_max_y > min_y + 24 {
                (min_y + eff_max_y) / 2
            } else {
                (eff_max_y - 2).clamp(min_y, eff_max_y)
            }
        }
        2 => {
            if eff_max_y > min_y + 24 {
                (eff_max_y - 12).clamp(min_y, eff_max_y)
            } else {
                (min_y + 2).clamp(min_y, eff_max_y)
            }
        }
        _ => {
            if floor_inside {
                floor_y
            } else {
                mid_y
            }
        }
    };
    (tx, ty)
}

fn is_inside_wp(cx: i16, cy: i16, wp: &crate::state::Waypoint, map_id: u16) -> bool {
    if (map_id == 47 || is_air_map(map_id)) && cy <= wp.min_y + wp.max_y && cx > wp.min_x && cx < wp.max_x {
        return true;
    }
    cx >= wp.min_x && cx <= wp.max_x && cy >= wp.min_y && cy <= wp.max_y
}

/// Bounded movement step mirroring `GameOps.MoveToward` + `ComputeSafeStepY` (Vực maima cliff clear).
pub fn move_toward(
    st: &mut SessionState,
    dst_x: i16,
    dst_y: i16,
    max_step: i16,
    exact: bool,
    now_ms: i64,
    last_move_ms: &mut i64,
    out: &mut Vec<Packet>,
) -> bool {
    let dx = dst_x - st.cx;
    let dy = dst_y - st.cy;
    let dist = dx.abs() + dy.abs();
    if dist <= if exact { 4 } else { 36 } {
        return true;
    }
    if now_ms - *last_move_ms < 140 {
        return false;
    }
    *last_move_ms = now_ms;

    let step = max_step.max(36);
    let (nx, raw_ny, is_final) = if dx.abs() <= step && dy.abs() <= step {
        (dst_x, dst_y, true)
    } else {
        let ratio = (step as f32) / ((dx.abs().max(dy.abs())).max(1) as f32);
        (
            st.cx + ((dx as f32) * ratio) as i16,
            st.cy + ((dy as f32) * ratio) as i16,
            false,
        )
    };

    let surface_y = st
        .map_grid
        .as_ref()
        .map(|g| g.find_floor_y(&st.tile_types, nx, raw_ny))
        .unwrap_or(raw_ny);
    let ny = if is_final && exact {
        raw_ny
    } else {
        compute_safe_step_y(raw_ny, surface_y, is_final && exact, is_air_map(st.map_id))
    };

    st.cdir = if nx >= st.cx { 1 } else { -1 };
    let y_changed = ny != st.cy;
    st.cx = nx;
    st.cy = ny;
    st.cx_send = nx;
    st.cy_send = ny;
    let on_air = st
        .map_grid
        .as_ref()
        .map(|g| g.tile_type_at_pixel(&st.tile_types, nx, ny) == 0)
        .unwrap_or(false);
    out.push(tx::char_move(on_air, nx, if y_changed { Some(ny) } else { None }));
    is_final
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn teleport_to_steps_at_180px_and_settles_safely() {
        let mut st = SessionState::default();
        st.cx = 100;
        st.cy = 300;
        let mut out = Vec::new();
        // >180px -> 1 bounded step of 180px (returns false)
        assert!(!teleport_to(&mut st, 420, 300, false, &mut out));
        assert_eq!(out.len(), 1);
        assert_eq!((st.cx, st.cy), (280, 300));

        // Remaining 140px (<=180px, >=80px) -> 2-shot settle (returns true)
        out.clear();
        assert!(teleport_to(&mut st, 420, 300, false, &mut out));
        assert_eq!(out.len(), 2);
        assert_eq!((st.cx, st.cy), (420, 300));

        // Short <80px -> 1-shot (returns true)
        out.clear();
        assert!(teleport_to(&mut st, 450, 300, false, &mut out));
        assert_eq!(out.len(), 1);
        assert_eq!((st.cx, st.cy), (450, 300));
    }

    #[test]
    fn portal_target_and_bounded_step_y_match_csharp() {
        assert_eq!(compute_portal_target(0, 260, 24, 336, false, false, 1200, 336, 0), (20, 336));
        assert_eq!(compute_portal_target(0, 260, 24, 336, false, false, 1200, 336, 1), (12, 298));
        assert_eq!(compute_portal_target(0, 260, 24, 336, false, false, 1200, 336, 2), (10, 324));
        // Map 66 edge case: floor_y=336 == min_y of wp (336..360) -> never dip underground to 358!
        assert_eq!(compute_portal_target(0, 336, 24, 360, false, false, 1200, 336, 1).1, 336);
        assert_eq!(compute_portal_target(1060, 0, 1108, 24, false, false, 1200, 360, 0).1, 12);
        assert_eq!(compute_portal_target(1060, 0, 1108, 24, false, false, 1200, 360, 1).1, 22);
        assert_eq!(compute_portal_target(1060, 0, 1108, 24, false, false, 1200, 360, 2).1, 2);

        // Multi-tier Map 71: curY=1080, rawY=860, top roof=240 -> must NOT jump 840px to 240!
        assert_eq!(compute_bounded_step_y(1080, 860, 240, 220, false, false), 860);
        // Nearby cliff: curY=420, rawY=360, surface=300 (120px up <= 220px) -> lifts cleanly to 300
        assert_eq!(compute_bounded_step_y(420, 360, 300, 220, false, false), 300);
        // Hard clamp <= 220px
        assert_eq!(compute_bounded_step_y(420, 100, 50, 220, false, false), 200);
    }
}
