using System;
using System.Collections.Generic;

namespace Mod.Core
{
    /// <summary>
    /// Tìm đường theo lưới tile 24px (BFS 2 tầng tránh T_SOLIDGROUND/T_LEFT/T_RIGHT/T_BOTTOM/T_DIE/T_TOP)
    /// kết hợp cắt thẳng (line-of-sight) từng bước <= maxHopPx để vượt vách đá/tầng ngầm (Map 69, 71, 73...)
    /// mà không bị TeaMobi server kéo ngược RESET_POINT.
    /// </summary>
    public static class TilePathfinder
    {
        public const int TileSize = 24;
        private const int MaxGridCells = 65536;
        private const int SolidMask = TileMap.T_LEFT | TileMap.T_RIGHT | TileMap.T_SOLIDGROUND | TileMap.T_BOTTOM | TileMap.T_DIE;

        public static bool IsBlockedTile(int tmw, int tmh, int[] types, int gx, int gy, bool blockTop)
        {
            if (gx < 0 || gy < 0 || gx >= tmw || gy >= tmh || types == null)
                return true;
            int idx = gy * tmw + gx;
            if (idx < 0 || idx >= types.Length)
                return true;
            int t = types[idx];
            if ((t & SolidMask) != 0)
                return true;
            if (blockTop && (t & TileMap.T_TOP) != 0)
                return true;
            return false;
        }

        public static bool IsSegmentClear(int tmw, int tmh, int[] types, int x0, int y0, int x1, int y1, bool blockTop)
        {
            int dx = x1 - x0;
            int dy = y1 - y0;
            int dist = System.Math.Max(System.Math.Abs(dx), System.Math.Abs(dy));
            int steps = System.Math.Max(1, (dist + 11) / 12);
            for (int s = 1; s <= steps; s++)
            {
                int px = x0 + (dx * s) / steps;
                int py = y0 + (dy * s) / steps;
                int gx = System.Math.Clamp(px / TileSize, 0, tmw - 1);
                int gy = System.Math.Clamp(System.Math.Max(0, py - 1) / TileSize, 0, tmh - 1);
                if (IsBlockedTile(tmw, tmh, types, gx, gy, blockTop))
                    return false;
            }
            return true;
        }

        public static bool TryComputeNextHop(
            int tmw, int tmh, int[] types,
            int curX, int curY, int dstX, int dstY, int maxHopPx,
            out int nextX, out int nextY, out bool reachedDest)
        {
            nextX = curX;
            nextY = curY;
            reachedDest = false;
            if (tmw <= 0 || tmh <= 0 || types == null || types.Length < tmw * tmh || tmw * tmh > MaxGridCells)
                return false;

            int hop = System.Math.Clamp(maxHopPx, 48, 200);
            int dx = dstX - curX;
            int dy = dstY - curY;
            if (System.Math.Abs(dx) <= hop && System.Math.Abs(dy) <= hop
                && IsSegmentClear(tmw, tmh, types, curX, curY, dstX, dstY, blockTop: true))
            {
                nextX = dstX;
                nextY = dstY;
                reachedDest = true;
                return true;
            }

            if (TryBfsHop(tmw, tmh, types, curX, curY, dstX, dstY, hop, blockTop: true, out nextX, out nextY, out reachedDest))
                return true;
            return TryBfsHop(tmw, tmh, types, curX, curY, dstX, dstY, hop, blockTop: false, out nextX, out nextY, out reachedDest);
        }

        private static bool TryBfsHop(
            int tmw, int tmh, int[] types,
            int curX, int curY, int dstX, int dstY, int hop, bool blockTop,
            out int nextX, out int nextY, out bool reachedDest)
        {
            nextX = curX;
            nextY = curY;
            reachedDest = false;

            int startGx = System.Math.Clamp(curX / TileSize, 0, tmw - 1);
            int startGy = System.Math.Clamp(System.Math.Max(0, curY - 1) / TileSize, 0, tmh - 1);
            int goalGx = System.Math.Clamp(dstX / TileSize, 0, tmw - 1);
            int goalGy = System.Math.Clamp(System.Math.Max(0, dstY - 1) / TileSize, 0, tmh - 1);

            if (!FindNearestOpenCell(tmw, tmh, types, startGx, startGy, blockTop, out startGx, out startGy))
                return false;
            if (!FindNearestOpenCell(tmw, tmh, types, goalGx, goalGy, blockTop, out goalGx, out goalGy))
                return false;

            int total = tmw * tmh;
            int startIdx = startGy * tmw + startGx;
            int goalIdx = goalGy * tmw + goalGx;
            if (startIdx == goalIdx)
            {
                nextX = dstX;
                nextY = dstY;
                reachedDest = true;
                return true;
            }

            int[] parent = new int[total];
            Array.Fill(parent, -1);
            int[] queue = new int[total];
            int head = 0, tail = 0;
            parent[startIdx] = startIdx;
            queue[tail++] = startIdx;

            bool found = false;
            int[] dxs = { -1, 1, 0, 0 };
            int[] dys = { 0, 0, -1, 1 };

            while (head < tail)
            {
                int u = queue[head++];
                if (u == goalIdx) { found = true; break; }
                int ux = u % tmw;
                int uy = u / tmw;
                for (int d = 0; d < 4; d++)
                {
                    int vx = ux + dxs[d];
                    int vy = uy + dys[d];
                    if (vx < 0 || vy < 0 || vx >= tmw || vy >= tmh) continue;
                    int v = vy * tmw + vx;
                    if (parent[v] != -1) continue;
                    if (IsBlockedTile(tmw, tmh, types, vx, vy, blockTop)) continue;
                    parent[v] = u;
                    queue[tail++] = v;
                }
            }
            if (!found) return false;

            var path = new List<int>(64);
            int cur = goalIdx;
            while (cur != startIdx)
            {
                path.Add(cur);
                cur = parent[cur];
            }
            path.Reverse();

            int maxPxX = System.Math.Max(TileSize, tmw * TileSize - 2);
            int maxPxY = System.Math.Max(TileSize, tmh * TileSize - 2);
            int safeHop = System.Math.Min(hop, 156);
            int bestIdx = 0;
            for (int i = 0; i < path.Count; i++)
            {
                int cell = path[i];
                int cxTile = cell % tmw;
                int cyTile = cell / tmw;
                int px = System.Math.Clamp(cxTile * TileSize + 12, 2, maxPxX);
                int rawPy = (types[cell] & TileMap.T_TOP) != 0 ? cyTile * TileSize : (cyTile + 1) * TileSize;
                int py = System.Math.Clamp(rawPy, 2, maxPxY);
                if (System.Math.Abs(px - curX) <= safeHop && System.Math.Abs(py - curY) <= safeHop
                    && IsSegmentClear(tmw, tmh, types, curX, curY, px, py, blockTop))
                {
                    bestIdx = i;
                }
                else if (i > 0)
                {
                    break;
                }
            }

            if (bestIdx == path.Count - 1
                && System.Math.Abs(dstX - curX) <= hop && System.Math.Abs(dstY - curY) <= hop
                && IsSegmentClear(tmw, tmh, types, curX, curY, dstX, dstY, blockTop))
            {
                nextX = dstX;
                nextY = dstY;
                reachedDest = true;
                return true;
            }

            int chosen = path[bestIdx];
            int cTileX = chosen % tmw;
            int cTileY = chosen / tmw;
            nextX = System.Math.Clamp(cTileX * TileSize + 12, 2, maxPxX);
            int chosenPy = (types[chosen] & TileMap.T_TOP) != 0 ? cTileY * TileSize : (cTileY + 1) * TileSize;
            nextY = System.Math.Clamp(chosenPy, 2, maxPxY);
            reachedDest = false;
            return true;
        }

        private static bool FindNearestOpenCell(int tmw, int tmh, int[] types, int gx, int gy, bool blockTop, out int ox, out int oy)
        {
            if (!IsBlockedTile(tmw, tmh, types, gx, gy, blockTop)) { ox = gx; oy = gy; return true; }
            for (int r = 1; r <= 3; r++)
            {
                for (int dy = -r; dy <= r; dy++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (System.Math.Abs(dx) + System.Math.Abs(dy) != r) continue;
                        int nx = gx + dx, ny = gy + dy;
                        if (!IsBlockedTile(tmw, tmh, types, nx, ny, blockTop)) { ox = nx; oy = ny; return true; }
                    }
                }
            }
            ox = gx; oy = gy;
            return false;
        }
    }
}
