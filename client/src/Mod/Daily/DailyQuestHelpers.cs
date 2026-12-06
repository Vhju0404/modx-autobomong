using System;
using System.Collections.Generic;
using Mod.Core;
using ModKit;

namespace Mod.Daily
{
    /// <summary>
    /// Helper parse nhiệm vụ, hàng đợi khu săn trộm, fallback vàng, chống lag và tìm thực thể.
    /// </summary>
    public sealed partial class DailyEngine
    {
        private bool PrepareThiefZoneQueue(long now)
        {
            int[][] reply = _thiefZoneReply;
            if (reply != null && _thiefAskAt > 0)
            {
                _thiefZoneReply = null;
                int[] ids = reply[0], pl = reply[1], mx = reply[2];
                var list = new List<int[]>();
                for (int i = 0; i < ids.Length && i < pl.Length; i++)
                {
                    int n = pl[i] - (ids[i] == TileMap.zoneID ? 1 : 0);
                    if (ids[i] < 0 || n <= 0) continue;
                    if (ids[i] != TileMap.zoneID && i < mx.Length && mx[i] > 0 && pl[i] >= mx[i]) continue;
                    list.Add(new[] { ids[i], n });
                }
                if (list.Count > 0) list.Sort((a, b) => b[1].CompareTo(a[1]));
                else
                {
                    int[] zList = DailyMobDb.ParseZoneRangeList(Profile.DailyThiefZones);
                    for (int i = 0; i < zList.Length; i++) list.Add(new[] { zList[i], 0 });
                }
                _thiefQueue = new int[list.Count];
                _thiefQueueN = new int[list.Count];
                for (int i = 0; i < list.Count; i++) { _thiefQueue[i] = list[i][0]; _thiefQueueN[i] = list[i][1]; }
                _thiefQi = 0;
                _thiefInZoneAt = 0;
                _thiefZoneTries = 0;
                return true;
            }
            if (now - _mapEnteredAt < 2500L) return false;
            if (_thiefAskAt == 0 || now - _thiefAskAt > 8000L)
            {
                if (_thiefAsks >= 2)
                {
                    _thiefQueue = DailyMobDb.ParseZoneRangeList(Profile.DailyThiefZones);
                    _thiefQueueN = new int[_thiefQueue.Length];
                    _thiefQi = 0;
                    return true;
                }
                _thiefAsks++;
                _thiefAskAt = now;
                _wantThiefZones = true;
                Service.gI().openUIZone();
            }
            SetNote("ZONE", "Hỏi DS khu tìm khu đông...");
            return false;
        }

        private bool ParseMobQuest(string raw)
        {
            string rawTrim = raw ?? "";
            string lowRaw = rawTrim.ToLowerInvariant();
            string mobPart, mapPart;
            int taiIdx = lowRaw.IndexOf(" tại ", StringComparison.Ordinal);
            if (taiIdx < 0) taiIdx = lowRaw.IndexOf(" tai ", StringComparison.Ordinal);
            string f = DailyMobDb.FoldVietnamese(rawTrim);
            int cut = f.IndexOf("phanthuong", StringComparison.Ordinal);
            if (cut > 0) f = f.Substring(0, cut);
            int dd = f.IndexOf("diadiem", StringComparison.Ordinal);
            if (dd > 0)
            {
                mobPart = f.Substring(0, dd);
                mapPart = f.Substring(dd + 7);
            }
            else if (taiIdx > 0)
            {
                mobPart = DailyMobDb.FoldVietnamese(rawTrim.Substring(0, taiIdx));
                string afterTai = DailyMobDb.FoldVietnamese(rawTrim.Substring(taiIdx + 5));
                int cut2 = afterTai.IndexOf("phanthuong", StringComparison.Ordinal);
                mapPart = cut2 > 0 ? afterTai.Substring(0, cut2) : afterTai;
            }
            else
            {
                mobPart = f;
                mapPart = "";
            }

            var tpl = new HashSet<int>();
            string best = "", bestRaw = "";
            int dbMap = -1, dbMob = -1;
            string dbBest = "", dbRaw = "";

            MobTemplate[] arr = Mob.arrMobTemplate;
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i] == null || string.IsNullOrEmpty(arr[i].name)) continue;
                    string n = DailyMobDb.FoldVietnamese(arr[i].name);
                    if (n.Length < 2 || !mobPart.Contains(n, StringComparison.Ordinal)) continue;
                    if (n.Length > best.Length) { best = n; bestRaw = arr[i].name.Trim(); tpl.Clear(); tpl.Add(i); }
                    else if (n == best) tpl.Add(i);
                }
            }
            for (int i = 0; i < DailyMobDb.Entries.Length; i++)
            {
                string n = DailyMobDb.FoldVietnamese(DailyMobDb.Entries[i].Name);
                if (mobPart.Contains(n, StringComparison.Ordinal) && n.Length > dbBest.Length)
                {
                    dbBest = n; dbMap = DailyMobDb.Entries[i].MapId; dbMob = DailyMobDb.Entries[i].TemplateId; dbRaw = DailyMobDb.Entries[i].Name;
                }
            }
            if ((tpl.Count == 0 || dbBest.Length > best.Length) && dbMob >= 0) { tpl.Clear(); tpl.Add(dbMob); bestRaw = dbRaw; }
            if (tpl.Count == 0) return false;

            int map = -1;
            string mapBest = "";
            string[] names = TileMap.mapNames;
            if (names != null && mapPart.Length > 0)
            {
                for (int i = 0; i < names.Length; i++)
                {
                    if (string.IsNullOrEmpty(names[i])) continue;
                    string n = DailyMobDb.FoldVietnamese(names[i]);
                    if (n.Length >= 3 && mapPart.Contains(n, StringComparison.Ordinal) && n.Length > mapBest.Length)
                    {
                        mapBest = n;
                        map = i;
                    }
                }
            }
            if (map < 0) map = dbMap;
            if (map < 0) return false;
            _qMap = map;
            _qMobs = tpl;
            _qMobName = !string.IsNullOrEmpty(bestRaw) ? bestRaw : "quái NV";
            return true;
        }

        private void SetupGoldFarm(Char me)
        {
            int mid = Profile.DailyGoldFarmMap >= 0 ? Profile.DailyGoldFarmMap : (me.ctaskId < 22 ? 10 : (me.ctaskId <= 23 ? 68 : (me.ctaskId <= 25 ? 77 : 80)));
            _qMap = mid;
            _qMobs = null;
            _qMobName = "mọi quái";
            _zoneChecked = false;
            QuestSummary = "Nhặt vàng: đánh quái Map " + mid;
        }

        private void TriggerGoldFallback(Char me, string reason)
        {
            _fallbackSelf = true;
            _helperWaitAt = 0;
            _helperSpotWaitAt = 0;
            if (IsLowGoldForDrop(me) || IsNoDropServer()) { _farmGold = true; SetupGoldFarm(me); }
            else QuestSummary = "Nhặt vàng Map " + _spotMap + " K" + _spotZone;
            LogDaily(reason + " -> chuyển dự phòng");
        }

        private bool IsLowGoldForDrop(Char me) => me != null && me.xu < System.Math.Max(50000L, _questNeed / 20L);

        private bool IsNoDropServer()
        {
            string k = GetServerKey();
            return k == "super1" || k == "super2" || k == "super3" || _noDropServers.Contains(k);
        }

        private string GetServerKey() => DailyMobDb.FoldVietnamese(ModConfig.CustomHost ?? "");

        private void TriggerLagRest(long now, string why)
        {
            long baseSec = System.Math.Clamp(Profile.DailyLagRestSec > 0 ? Profile.DailyLagRestSec : 60, 10, 600);
            _restStreak = (_lastRestEnd > 0 && now - _lastRestEnd < 300000L) ? System.Math.Min(_restStreak + 1, 3) : 0;
            long sec = System.Math.Min(600L, baseSec << _restStreak);
            _restUntil = now + sec * 1000L;
            _pendingHit = false;
            _noDmgHits = 0;
            LogDaily("Server lag (" + why + ") -> nghỉ " + sec + "s");
            DropFlagIfUsed();
        }

        private bool IsRestingFromLag(long now)
        {
            if (_restUntil == 0) return false;
            if (now < _restUntil) { SetNote("BUFF", "Nghỉ lag còn " + ((_restUntil - now + 999L) / 1000L) + "s..."); return true; }
            _restUntil = 0;
            _lastRestEnd = now;
            return false;
        }

        private int[] ParseDispatchPeer()
        {
            if (string.IsNullOrEmpty(DispatchPeer)) return null;
            string[] p = DispatchPeer.Split('|');
            if (p.Length >= 3 && int.TryParse(p[0].Trim(), out int m) && int.TryParse(p[1].Trim(), out int z) && int.TryParse(p[2].Trim(), out int cid))
                return new[] { m, z, cid };
            return null;
        }

        private static Mob FindNearestAliveMob(Char me, HashSet<int> mobs)
        {
            if (GameScr.vMob == null) return null;
            Mob best = null;
            int bestD = int.MaxValue;
            for (int i = 0; i < GameScr.vMob.size(); i++)
            {
                Mob m = GameScr.vMob.elementAt(i) as Mob;
                if (m == null || m.hp <= 0 || m.status == 0 || m.status == 1 || m.isMobMe) continue;
                if (mobs != null && mobs.Count > 0 && !mobs.Contains(m.templateId)) continue;
                int d = System.Math.Abs(me.cx - m.x) + System.Math.Abs(me.cy - m.y);
                if (d < bestD) { bestD = d; best = m; }
            }
            return best;
        }

        private static bool HasHostileBossInZone(Char me)
        {
            if (me == null || GameScr.vCharInMap == null) return false;
            for (int i = 0; i < GameScr.vCharInMap.size(); i++)
            {
                Char c = GameScr.vCharInMap.elementAt(i) as Char;
                if (c != null && c != me && c.charID < 0 && !c.isDie && c.cHP > 0 && c.cTypePk == 5)
                    return true;
            }
            return false;
        }

        private static int CountOtherPlayers(Char me)
        {
            if (me == null || GameScr.vCharInMap == null) return 0;
            int cnt = 0;
            for (int i = 0; i < GameScr.vCharInMap.size(); i++)
            {
                Char c = GameScr.vCharInMap.elementAt(i) as Char;
                if (c != null && c != me && c.charID > 0 && !c.isDie && c.cHP > 0)
                    cnt++;
            }
            return cnt;
        }

        private static Char FindCharById(int cid)
        {
            if (cid == 0 || GameScr.vCharInMap == null) return null;
            for (int i = 0; i < GameScr.vCharInMap.size(); i++)
            {
                Char c = GameScr.vCharInMap.elementAt(i) as Char;
                if (c != null && c.charID == cid) return c;
            }
            return null;
        }

        private Char FindThiefInMap(Char me, long now)
        {
            if (GameScr.vCharInMap == null) return null;
            Char best = null;
            int bestD = int.MaxValue;
            for (int i = 0; i < GameScr.vCharInMap.size(); i++)
            {
                Char c = GameScr.vCharInMap.elementAt(i) as Char;
                if (c == null || c == me || string.IsNullOrEmpty(c.cName) || c.charID >= 0 || c.cHP <= 0 || c.statusMe == 14) continue;
                if (c.charID == -me.charID) continue;
                if (c.cHP <= 1 && c.charID == _thiefStuckId && now < _thiefStuckBlockUntil) continue;
                string n = DailyMobDb.FoldVietnamese(c.cName);
                if (!n.Contains("trom", StringComparison.Ordinal) && !n.Contains("thief", StringComparison.Ordinal)) continue;
                int d = System.Math.Abs(me.cx - c.cx) + System.Math.Abs(me.cy - c.cy);
                if (d < bestD) { bestD = d; best = c; }
            }
            return best;
        }

        private static string GetLockedMapReason(Char me, int mapId)
        {
            if (me == null || mapId < 0) return null;
            int tid = (me.taskMaint != null && me.taskMaint.taskId > 0) ? me.taskMaint.taskId : me.ctaskId;
            if (tid <= 0) return null;
            if (mapId >= 92 && mapId <= 103 && mapId != 95 && mapId != 101 && tid < 25) return "chưa mở map Tương Lai";
            if (mapId >= 105 && mapId <= 110 && tid <= 30) return "chưa mở map Cold";
            if (mapId >= 63 && mapId <= 83 && tid < 22) return "chưa mở map Nappa";
            return null;
        }

        private static int SafeGender(Char me) => (me != null && me.cgender >= 0 && me.cgender <= 2) ? me.cgender : 0;
    }
}
