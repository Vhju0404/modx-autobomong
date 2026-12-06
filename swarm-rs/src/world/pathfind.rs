use std::collections::VecDeque;

use crate::world::shared::{MapGrid, TILE_SIZE, T_TOP};

pub const T_LEFT: i32 = 4;
pub const T_RIGHT: i32 = 8;
pub const T_SOLIDGROUND: i32 = 4096;
pub const T_BOTTOM: i32 = 8192;
pub const T_DIE: i32 = 16384;

const SOLID_MASK: i32 = T_LEFT | T_RIGHT | T_SOLIDGROUND | T_BOTTOM | T_DIE;
const MAX_GRID_CELLS: usize = 65_536;

pub fn is_blocked_tile(grid: &MapGrid, types: &[i32], gx: i32, gy: i32, block_top: bool) -> bool {
    let tmw = grid.tmw as i32;
    let tmh = grid.tmh as i32;
    if gx < 0 || gy < 0 || gx >= tmw || gy >= tmh {
        return true;
    }
    let idx = (gy as usize) * (grid.tmw as usize) + (gx as usize);
    let Some(&t) = types.get(idx) else { return true };
    if (t & SOLID_MASK) != 0 {
        return true;
    }
    if block_top && (t & T_TOP) != 0 {
        return true;
    }
    false
}

pub fn is_segment_clear(
    grid: &MapGrid,
    types: &[i32],
    x0: i16,
    y0: i16,
    x1: i16,
    y1: i16,
    block_top: bool,
) -> bool {
    let tmw = grid.tmw as i32;
    let tmh = grid.tmh as i32;
    if tmw <= 0 || tmh <= 0 {
        return true;
    }
    let dx = (x1 as i32) - (x0 as i32);
    let dy = (y1 as i32) - (y0 as i32);
    let dist = dx.abs().max(dy.abs());
    let steps = ((dist + 11) / 12).max(1);
    for s in 1..=steps {
        let px = (x0 as i32) + (dx * s) / steps;
        let py = (y0 as i32) + (dy * s) / steps;
        let gx = (px / (TILE_SIZE as i32)).clamp(0, tmw - 1);
        let gy = ((py - 1).max(0) / (TILE_SIZE as i32)).clamp(0, tmh - 1);
        if is_blocked_tile(grid, types, gx, gy, block_top) {
            return false;
        }
    }
    true
}

/// Mirror `TilePathfinder.TryComputeNextHop`: 2-pass tile-grid BFS + line-of-sight hop smoothing
/// so bots cleanly navigate around solid walls/ceilings/floors on Map 69/71/73 without RESET_POINT.
pub fn find_next_hop(
    grid: &MapGrid,
    types: &[i32],
    cur_x: i16,
    cur_y: i16,
    dst_x: i16,
    dst_y: i16,
    max_hop_px: i16,
) -> Option<(i16, i16, bool)> {
    let total = (grid.tmw as usize).saturating_mul(grid.tmh as usize);
    if total == 0 || total > MAX_GRID_CELLS || types.len() < total {
        return None;
    }
    let hop = max_hop_px.clamp(48, 200);
    if (dst_x - cur_x).abs() <= hop
        && (dst_y - cur_y).abs() <= hop
        && is_segment_clear(grid, types, cur_x, cur_y, dst_x, dst_y, true)
    {
        return Some((dst_x, dst_y, true));
    }
    bfs_hop(grid, types, cur_x, cur_y, dst_x, dst_y, hop, true)
        .or_else(|| bfs_hop(grid, types, cur_x, cur_y, dst_x, dst_y, hop, false))
}

fn find_nearest_open(grid: &MapGrid, types: &[i32], gx: i32, gy: i32, block_top: bool) -> Option<(i32, i32)> {
    if !is_blocked_tile(grid, types, gx, gy, block_top) {
        return Some((gx, gy));
    }
    for r in 1i32..=3 {
        for dy in -r..=r {
            for dx in -r..=r {
                if dx.abs() + dy.abs() != r {
                    continue;
                }
                let nx = gx + dx;
                let ny = gy + dy;
                if !is_blocked_tile(grid, types, nx, ny, block_top) {
                    return Some((nx, ny));
                }
            }
        }
    }
    None
}

fn bfs_hop(
    grid: &MapGrid,
    types: &[i32],
    cur_x: i16,
    cur_y: i16,
    dst_x: i16,
    dst_y: i16,
    hop: i16,
    block_top: bool,
) -> Option<(i16, i16, bool)> {
    let tmw = grid.tmw as i32;
    let tmh = grid.tmh as i32;
    let start_gx = ((cur_x as i32) / (TILE_SIZE as i32)).clamp(0, tmw - 1);
    let start_gy = (((cur_y as i32) - 1).max(0) / (TILE_SIZE as i32)).clamp(0, tmh - 1);
    let goal_gx = ((dst_x as i32) / (TILE_SIZE as i32)).clamp(0, tmw - 1);
    let goal_gy = (((dst_y as i32) - 1).max(0) / (TILE_SIZE as i32)).clamp(0, tmh - 1);

    let (sx, sy) = find_nearest_open(grid, types, start_gx, start_gy, block_top)?;
    let (ex, ey) = find_nearest_open(grid, types, goal_gx, goal_gy, block_top)?;

    let total = (tmw as usize) * (tmh as usize);
    let start_idx = (sy as usize) * (tmw as usize) + (sx as usize);
    let goal_idx = (ey as usize) * (tmw as usize) + (ex as usize);
    if start_idx == goal_idx {
        return Some((dst_x, dst_y, true));
    }

    let mut parent = vec![usize::MAX; total];
    let mut queue = VecDeque::with_capacity(256);
    parent[start_idx] = start_idx;
    queue.push_back(start_idx);

    let mut found = false;
    while let Some(u) = queue.pop_front() {
        if u == goal_idx {
            found = true;
            break;
        }
        let ux = (u % (tmw as usize)) as i32;
        let uy = (u / (tmw as usize)) as i32;
        for (dx, dy) in [(-1, 0), (1, 0), (0, -1), (0, 1)] {
            let vx = ux + dx;
            let vy = uy + dy;
            if vx < 0 || vy < 0 || vx >= tmw || vy >= tmh {
                continue;
            }
            let v = (vy as usize) * (tmw as usize) + (vx as usize);
            if parent[v] != usize::MAX {
                continue;
            }
            if is_blocked_tile(grid, types, vx, vy, block_top) {
                continue;
            }
            parent[v] = u;
            queue.push_back(v);
        }
    }
    if !found {
        return None;
    }

    let mut path = Vec::with_capacity(64);
    let mut cur = goal_idx;
    while cur != start_idx {
        path.push(cur);
        cur = parent[cur];
    }
    path.reverse();

    let max_px_x = (grid.pxw() - 2).max(TILE_SIZE);
    let max_px_y = (grid.pxh() - 2).max(TILE_SIZE);
    let safe_hop = hop.min(156);
    let mut best_i = 0usize;
    for (i, &cell) in path.iter().enumerate() {
        let cx_tile = (cell % (tmw as usize)) as i16;
        let cy_tile = (cell / (tmw as usize)) as i16;
        let px = (cx_tile * TILE_SIZE + 12).clamp(2, max_px_x);
        let raw_py = if (types[cell] & T_TOP) != 0 {
            cy_tile * TILE_SIZE
        } else {
            (cy_tile + 1) * TILE_SIZE
        };
        let py = raw_py.clamp(2, max_px_y);
        if (px - cur_x).abs() <= safe_hop
            && (py - cur_y).abs() <= safe_hop
            && is_segment_clear(grid, types, cur_x, cur_y, px, py, block_top)
        {
            best_i = i;
        } else if i > 0 {
            break;
        }
    }

    if best_i + 1 == path.len()
        && (dst_x - cur_x).abs() <= hop
        && (dst_y - cur_y).abs() <= hop
        && is_segment_clear(grid, types, cur_x, cur_y, dst_x, dst_y, block_top)
    {
        return Some((dst_x, dst_y, true));
    }

    let cell = path[best_i];
    let cx_tile = (cell % (tmw as usize)) as i16;
    let cy_tile = (cell / (tmw as usize)) as i16;
    let nx = (cx_tile * TILE_SIZE + 12).clamp(2, max_px_x);
    let chosen_py = if (types[cell] & T_TOP) != 0 {
        cy_tile * TILE_SIZE
    } else {
        (cy_tile + 1) * TILE_SIZE
    };
    let ny = chosen_py.clamp(2, max_px_y);
    Some((nx, ny, false))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn bfs_routes_over_vertical_wall_like_map71_without_clipping_solid() {
        // 40x20 grid (960x480px) with solid floor at row 19 and tall solid wall at col 20 (rows 6..=18)
        let tmw = 40u16;
        let tmh = 20u16;
        let grid = MapGrid { tmw, tmh, maps: vec![0; (tmw * tmh) as usize] };
        let mut types = vec![0i32; (tmw * tmh) as usize];
        for x in 0..tmw as usize {
            types[19 * tmw as usize + x] = T_TOP | T_SOLIDGROUND;
        }
        for y in 6..=18 {
            types[y * tmw as usize + 20] = T_SOLIDGROUND | T_LEFT | T_RIGHT;
        }

        // Start right of wall (700, 456), goal left of wall (24, 456)
        let mut cx = 700i16;
        let mut cy = 456i16;
        let mut reached = false;
        for _ in 0..25 {
            let (nx, ny, done) = find_next_hop(&grid, &types, cx, cy, 24, 456, 180).expect("path exists");
            assert!((nx - cx).abs() <= 180 && (ny - cy).abs() <= 180, "hop exceeded 180px: ({cx},{cy})->({nx},{ny})");
            assert!(is_segment_clear(&grid, &types, cx, cy, nx, ny, true), "clipped solid wall: ({cx},{cy})->({nx},{ny})");
            cx = nx;
            cy = ny;
            if done {
                reached = true;
                break;
            }
        }
        assert!(reached, "failed to reach goal around wall, stopped at ({cx},{cy})");
        assert_eq!((cx, cy), (24, 456));
    }
}
