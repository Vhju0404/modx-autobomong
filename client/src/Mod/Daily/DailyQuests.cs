using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Mod.Core;
using ModKit;

namespace Mod.Daily
{
    /// <summary>
    /// Thực thi 4 loại nhiệm vụ Bò Mộng (Pem quái, Nhặt vàng 3 cách, Hạ người Clone, Săn ăn trộm)
    /// và vòng Acc Phụ (Nhả vàng / Clone).
    /// </summary>
    public sealed partial class DailyEngine
    {
        private bool SetupQuest(int t, string raw, string f, long now)
        {
            Char me = GameOps.Me;
            LeaveQuest();
            _waitTries = 0;
            _deaths = 0;
            _goldPicks = 0;
            _farmGold = false;
            _questNeed = 0;
            ProgDone = -1;
            ProgNeed = -1;
            _lastServerGoldProgAt = 0;

            int g = SafeGender(me);
            if (t == DailyMobDb.T_MOB || t == DailyMobDb.T_THIEF || (t == DailyMobDb.T_GOLD && Profile.DailyGoldWay == 2))
                DropFlagIfUsed();

            if (t == DailyMobDb.T_MOB)
            {
                if (!ParseMobQuest(raw))
                {
                    if (f.Contains("nguoi", StringComparison.Ordinal))
                    {
                        QuestType = DailyMobDb.T_KILL;
                        QuestSummary = DailyMobDb.TypeName[DailyMobDb.T_KILL];
                        if (!IsQuestTypeEnabled(DailyMobDb.T_KILL)) { CancelQuest(now, "loại đã tắt"); return false; }
                        return SetupQuest(DailyMobDb.T_KILL, raw, f, now);
                    }
                    CancelQuest(now, "không đọc được tên quái / map");
                    return false;
                }
                string lockWhy = GetLockedMapReason(me, _qMap);
                if (!string.IsNullOrEmpty(lockWhy)) { CancelQuest(now, lockWhy); return false; }
                QuestSummary = "Pem " + _qMobName + " (Map " + _qMap + ")";
                return true;
            }
            if (t == DailyMobDb.T_GOLD)
            {
                int way = Profile.DailyGoldWay;
                _questNeed = DailyMobDb.ParseGoldNeed(f);
                _farmGold = (way == 2);
                _noDropDeaths = 0;
                if ((way == 0 && IsLowGoldForDrop(me)) || (way != 2 && IsNoDropServer())) _farmGold = true;
                if (_farmGold)
                {
                    SetupGoldFarm(me);
                }
                else
                {
                    _spotMap = DailyMobDb.PickSpotMap(Profile.DailyGoldSpotMode, Profile.DailyGoldSpotMap, g);
                    _spotZone = Profile.DailyGoldZoneMode == 1 ? Profile.DailyGoldZoneId : (2 + _rng.Next(13));
                    QuestSummary = way == 1 ? "Nhặt vàng acc phụ nhả" : ("Nhặt vàng Map " + _spotMap + " K" + _spotZone);
                }
                return true;
            }
            if (t == DailyMobDb.T_KILL)
            {
                _killCount = 0;
                QuestSummary = "Hạ người: đánh acc clone";
                return true;
            }
            if (t == DailyMobDb.T_THIEF)
            {
                _thiefIdx = -1;
                _thiefMapAt = 0;
                _thiefZoneAt = now;
                _thiefSeenAt = 0;
                _thiefQueue = null;
                _thiefAskAt = 0;
                _thiefAsks = 0;
                QuestSummary = "Săn ăn trộm";
                return true;
            }
            return false;
        }

        private void ApplyInitialProgress(int t, string raw, string folded)
        {
            long[] fr = DailyMobDb.ParseFraction(raw);
            if (fr != null && fr[1] > 0) { ProgDone = fr[0]; ProgNeed = fr[1]; return; }
            if (t == DailyMobDb.T_GOLD && _questNeed > 0) { ProgDone = 0; ProgNeed = _questNeed; return; }
            Match m = TargetCountRegex.Match(folded);
            if (m.Success && long.TryParse(m.Groups[1].Value.Replace(".", "").Replace(",", ""), out long need) && need > 0 && need <= 100000)
            {
                ProgDone = 0;
                ProgNeed = need;
            }
        }

        private void TryAddGoldProgressFromText(string raw, string folded, long now)
        {
            if (folded.Contains("phanthuong", StringComparison.Ordinal) || folded.Contains("mat", StringComparison.Ordinal) || folded.Contains("roi", StringComparison.Ordinal)) return;
            Match m = PickedGoldRegex.Match(folded);
            if (!m.Success) return;
            long v = DailyMobDb.ParseGoldNumber(m.Groups[1].Value, m.Groups[2].Value);
            if (v <= 0) return;
            if (ProgNeed <= 0 && _questNeed > 0) ProgNeed = _questNeed;
            if (ProgDone < 0) ProgDone = 0;
            ProgDone += v;
            if (ProgNeed > 0 && ProgDone > ProgNeed) ProgDone = ProgNeed;
            _lastServerGoldProgAt = now;
        }

        private void DoCurrentQuest(Char me, long now)
        {
            if (Profile.DailyMaxMinutes > 0 && now - _questAt > Profile.DailyMaxMinutes * 60000L)
            {
                CancelQuest(now, "quá " + Profile.DailyMaxMinutes + " phút");
                return;
            }
            switch (QuestType)
            {
                case DailyMobDb.T_MOB: DoMobQuest(me, now, _qMap, _qMobs, Profile.DailyMobPickGold); break;
                case DailyMobDb.T_GOLD: DoGoldQuest(me, now); break;
                case DailyMobDb.T_KILL: DoKillQuest(me, now); break;
                case DailyMobDb.T_THIEF: DoThiefQuest(me, now); break;
                default: _state = S_IDLE; break;
            }
        }

        private void DoMobQuest(Char me, long now, int map, HashSet<int> mobs, bool pickGoldFirst)
        {
            if (TileMap.mapID != map)
            {
                _zoneChecked = false;
                GoMap(map, now);
                SetNote("TRAVEL", "Bay tới Map " + map + " (" + QuestSummary + ")");
                return;
            }
            if (!_zoneChecked)
            {
                _zoneChecked = true;
                _zoneTries = 0;
                _spotArrive = now;
                if (Profile.DailyMobZoneMode == 0)
                {
                    int others = CountOtherPlayers(me);
                    bool hasBoss = HasHostileBossInZone(me);
                    bool hasMobNow = FindNearestAliveMob(me, mobs) != null;
                    bool crowded = others > 2 || (TileMap.zoneID == 0 && (others >= 1 || _deaths >= 1));
                    bool emptyLowZone = !hasMobNow && TileMap.zoneID <= 1 && !(map >= 63 && map <= 83 && TileMap.zoneID == 1);
                    if (hasBoss || crowded || emptyLowZone)
                    {
                        _lastMobZoneAskAt = now;
                        RequestQuietZoneSwitch();
                        SetNote("ZONE", hasBoss ? "Có Boss -> đổi khu vắng" : (crowded ? $"Khu đông ({others + 1} người) -> tìm khu vắng" : "Hết quái -> tìm khu vắng"));
                        return;
                    }
                }
            }
            if (Profile.DailyMobZoneMode == 0 && HasHostileBossInZone(me) && now - _lastMobZoneAskAt > 5000L)
            {
                _lastMobZoneAskAt = now;
                RequestQuietZoneSwitch();
                SetNote("ZONE", "Boss vừa ra -> né sang khu khác");
                return;
            }
            if (pickGoldFirst && TryPickGoldOnGround(me, now, false)) return;

            Mob target = FindNearestAliveMob(me, mobs);
            if (target != null)
            {
                _noMobAt = 0;
                if (Profile.DailyMobUseTdlt && GameScr.canAutoPlay && !GameScr.isAutoPlay)
                    GameScr.isAutoPlay = true;
                if (!Profile.DailyMobUseTdlt || !GameScr.canAutoPlay)
                    AttackMob(me, target, now);
                SetNote("QUEST", QuestSummary + " · K" + TileMap.zoneID);
                return;
            }
            if (_noMobAt == 0) _noMobAt = now;
            long waitMs = Profile.DailyNoMobSwitchSec > 0
                ? System.Math.Clamp(Profile.DailyNoMobSwitchSec, 3, 120) * 1000L
                : 0L;
            if (waitMs > 0 && now - _noMobAt > waitMs && now - _lastMobZoneAskAt > 5000L)
            {
                _noMobAt = now;
                _lastMobZoneAskAt = now;
                RequestQuietZoneSwitch();
            }
            SetNote("QUEST", "Chờ quái " + _qMobName + " · K" + TileMap.zoneID);
        }

        private void DoGoldQuest(Char me, long now)
        {
            if (_xuAtPick >= 0)
            {
                if (now - _xuPickWatchAt > 3000L) _xuAtPick = -1;
                else if (me.xu > _xuAtPick)
                {
                    long delta = me.xu - _xuAtPick;
                    _xuAtPick = -1;
                    if (now - _lastServerGoldProgAt > 1500L)
                    {
                        if (ProgNeed <= 0 && _questNeed > 0) ProgNeed = _questNeed;
                        if (ProgDone < 0) ProgDone = 0;
                        ProgDone = ProgNeed > 0 ? System.Math.Min(ProgNeed, ProgDone + delta) : (ProgDone + delta);
                    }
                }
            }
            if (_farmGold)
            {
                DropFlagIfUsed();
                DoMobQuest(me, now, _qMap, null, true);
                return;
            }
            if (Profile.DailyGoldWay == 1 && !_fallbackSelf)
            {
                int[] peer = ParseDispatchPeer();
                if (peer == null)
                {
                    if (_helperWaitAt == 0) _helperWaitAt = now;
                    if (now - _helperWaitAt > 30000L) { TriggerGoldFallback(me, "Chờ acc nhả vàng > 30s"); return; }
                    SetNote("QUEST", "Chờ QLTK ghép acc nhả vàng...");
                    return;
                }
                _helperWaitAt = 0;
                if (!MoveToSpot(peer[0], peer[1], now)) { SetNote("TRAVEL", "Tới chỗ acc nhả vàng Map " + peer[0] + " K" + peer[1]); return; }
                if (_helperSpotWaitAt == 0) _helperSpotWaitAt = now;
                if (TryPickGoldOnGround(me, now, true)) { _helperSpotWaitAt = now; SetNote("QUEST", "Nhặt vàng acc phụ nhả (" + _goldPicks + ")"); return; }
                if (now - _helperSpotWaitAt > 45000L) { TriggerGoldFallback(me, "Chờ vàng > 45s"); return; }
                Char h = FindCharById(peer[2]);
                if (h != null && (System.Math.Abs(me.cx - h.cx) > 80 || System.Math.Abs(me.cy - h.cy) > 80) && now - _moveAt > 350L)
                {
                    _moveAt = now;
                    GameOps.TeleportTo(h.cx, h.cy, snapFloor: true);
                }
                SetNote("QUEST", h != null ? "Chờ acc phụ nhả vàng..." : "Chờ acc phụ quay lại khu...");
                return;
            }
            if (WaitAfterRevive(me, now, _spotMap)) return;
            if (!MoveToSpot(_spotMap, _spotZone, now)) { SetNote("TRAVEL", "Tới Map " + _spotMap + " K" + _spotZone + " (nhặt vàng)"); return; }
            if (now - _mapEnteredAt < 2000L) return;
            if (TryPickGoldOnGround(me, now, false)) { SetNote("QUEST", "Nhặt vàng của mình (" + _goldPicks + ")"); return; }
            PerformSelfDropHit(me, now, "nhặt vàng");
        }

        private void DoKillQuest(Char me, long now)
        {
            if (WaitAfterRevive(me, now, -1) || RunKiRefillAtHome(me, now)) return;
            int[] peer = ParseDispatchPeer();
            if (peer == null)
            {
                if (_helperWaitAt == 0) _helperWaitAt = now;
                if (now - _helperWaitAt > 45000L) { _helperWaitAt = 0; CancelQuest(now, "không có acc clone cùng server"); return; }
                SetNote("QUEST", "Chờ QLTK ghép acc clone...");
                return;
            }
            _helperWaitAt = 0;
            if (!MoveToSpot(peer[0], peer[1], now)) { SetNote("TRAVEL", "Tới chỗ acc clone Map " + peer[0] + " K" + peer[1]); return; }
            if (now - _mapEnteredAt < 2000L) return;

            Char target = FindCharById(peer[2]);
            if (target == null || target.cHP <= 0 || target.statusMe == 14)
            {
                if (target != null && target == _killTarget && now - _killAt < 3000L)
                {
                    _killTarget = null;
                    _killCount++;
                    _helperSpotWaitAt = now;
                    if (ProgNeed > 0) ProgDone = System.Math.Min(ProgNeed, System.Math.Max(ProgDone + 1, _killCount));
                }
                if (target == null)
                {
                    if (_helperSpotWaitAt == 0) _helperSpotWaitAt = now;
                    else if (now - _helperSpotWaitAt > 60000L) { _helperSpotWaitAt = 0; CancelQuest(now, "chờ acc clone > 60s"); return; }
                }
                SetNote("QUEST", "Chờ acc clone quay lại (hạ " + _killCount + ")");
                return;
            }
            if (!EnsureBlackFlag(me, now) || now - _flagSeenAt < 1000L) return;
            if (target.cFlag == 0 || target.cFlag == -1 || target.statusMe == 5)
            {
                SetNote("QUEST", "Chờ acc clone bật cờ đen...");
                return;
            }
            _helperSpotWaitAt = now;
            _killTarget = target;
            _killAt = now;
            AttackChar(me, target, now);
            SetNote("QUEST", "Đánh acc clone " + target.cName + " (" + _killCount + ")");
        }

        private void DoThiefQuest(Char me, long now)
        {
            if (RunKiRefillAtHome(me, now)) return;
            int[] maps = DailyMobDb.ParseIntListCsv(Profile.DailyThiefMaps);
            if (maps.Length == 0) maps = new[] { 84, 5 };
            if (_thiefIdx < 0) { _thiefIdx = 0; _thiefMapAt = now; _thiefQueue = null; }
            int map = maps[_thiefIdx % maps.Length];
            if (TileMap.mapID != map)
            {
                GoMap(map, now);
                _thiefMapAt = now;
                _thiefQueue = null;
                _thiefAskAt = 0;
                _thiefAsks = 0;
                SetNote("TRAVEL", "Bay tới Map " + map + " dò ăn trộm");
                return;
            }
            Char thief = FindThiefInMap(me, now);
            if (thief != null)
            {
                if (thief.cHP <= 1)
                {
                    if (_thiefStuckId != thief.charID) { _thiefStuckId = thief.charID; _thiefStuckAt = now; }
                    else if (now - _thiefStuckAt > 4000L) { _thiefStuckBlockUntil = now + 15000L; _thiefSeenAt = 0; return; }
                }
                _thiefSeenAt = now;
                AttackChar(me, thief, now);
                SetNote("QUEST", "Đánh " + thief.cName + " (K" + TileMap.zoneID + ")");
                return;
            }
            if (now - _thiefSeenAt < 5000L) return;
            long mapLim = System.Math.Max(30, Profile.DailyThiefMapSec > 0 ? Profile.DailyThiefMapSec : 180) * 1000L;
            if (now - _thiefMapAt > mapLim && maps.Length > 1)
            {
                _thiefIdx = (_thiefIdx + 1) % maps.Length;
                _thiefMapAt = now;
                _thiefQueue = null;
                return;
            }
            if (_thiefQueue == null && !PrepareThiefZoneQueue(now)) return;
            if (_thiefQi >= _thiefQueue.Length)
            {
                _thiefIdx = (_thiefIdx + 1) % maps.Length;
                _thiefMapAt = now;
                _thiefQueue = null;
                return;
            }
            int z = _thiefQueue[_thiefQi];
            long stayMs = System.Math.Max(3, Profile.DailyThiefZoneSec > 0 ? Profile.DailyThiefZoneSec : 11) * 1000L;
            if (TileMap.zoneID == z)
            {
                if (_thiefInZoneAt == 0) _thiefInZoneAt = now;
                if (now - _thiefInZoneAt < stayMs) { SetNote("QUEST", "Dò ăn trộm K" + z); return; }
                _thiefQi++;
                _thiefInZoneAt = 0;
                _thiefZoneTries = 0;
                return;
            }
            _thiefInZoneAt = 0;
            if (_thiefZoneTries >= 2 && now - _thiefZoneAt > 15000L) { _thiefQi++; _thiefZoneTries = 0; return; }
            if (now - _thiefZoneAt >= 4500L)
            {
                _thiefZoneAt = now;
                _thiefZoneTries++;
                Service.gI().requestChangeZone(z, -1);
            }
            SetNote("ZONE", "Sang K" + z + " dò ăn trộm");
        }

        private void HelperTick(Char me, long now)
        {
            HelperReady = false;
            if (HandleDeath(me, now) || IsRestingFromLag(now)) return;
            if (Role == ROLE_GOLD && (IsNoDropServer() || me.xu < 50000L))
            {
                DropFlagIfUsed();
                SetNote("DONE", "Acc nhả vàng nghỉ (hết vàng / server khóa rơi)");
                return;
            }
            int map = DailyMobDb.PickSpotMap(Profile.DailyWaitMapMode, Profile.DailyWaitMapId, SafeGender(me));
            int zone = Profile.DailyWaitZoneId >= 0 ? Profile.DailyWaitZoneId : 7;
            if (WaitAfterRevive(me, now, map)) return;
            if (!MoveToSpot(map, zone, now)) { SetNote("TRAVEL", "Acc phụ tới Map " + map + " K" + zone); return; }

            HelperReady = true;
            HelperMap = TileMap.mapID;
            HelperZone = TileMap.zoneID;

            int[] clients = DailyMobDb.ParseIntListCsv(DispatchClients);
            Char clientHere = null;
            for (int i = 0; i < clients.Length; i++)
            {
                Char c = FindCharById(clients[i]);
                if (c != null) { clientHere = c; break; }
            }

            if (Role == ROLE_CLONE)
            {
                if (!EnsureBlackFlag(me, now)) SetNote("QUEST", "Clone bật cờ đen...");
                else SetNote("QUEST", clientHere != null ? ("Clone phục vụ " + clientHere.cName) : ("Clone đứng chờ K" + TileMap.zoneID));
                return;
            }
            if (clientHere == null && (Profile.DailyWaitOnlyWhenClient || clients.Length == 0))
            {
                SetNote("QUEST", "Nhả vàng đứng chờ ghép cặp K" + TileMap.zoneID);
                return;
            }
            if (clientHere != null && System.Math.Abs(me.cx - clientHere.cx) > 60 && now - _moveAt > 350L)
            {
                _moveAt = now;
                GameOps.TeleportTo(clientHere.cx, clientHere.cy, snapFloor: true);
                return;
            }
            PerformSelfDropHit(me, now, "nhả vàng");
        }
    }
}
