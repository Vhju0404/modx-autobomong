using System;
using Mod.Core;
using ModKit;

namespace Mod.Daily
{
    /// <summary>
    /// Hồi sinh, đậu thần, chiến đấu mob/char, nhặt vàng, bật/tắt cờ đen và hồi KI tại nhà.
    /// </summary>
    public sealed partial class DailyEngine
    {
        private static readonly int[] BasicAttackSkillIds = { 0, 2, 4, 1, 3, 5, 9, 17 };
        private readonly MyVector _emptyVec = new MyVector();
        private readonly MyVector _targetVec = new MyVector();

        private bool HandleDeath(Char me, long now)
        {
            bool dead = GameOps.IsDead;
            if (!dead)
            {
                if (_deadAt != 0) OnRevived(me, now);
                _deadAt = 0;
                return false;
            }
            if (_deadAt == 0)
            {
                _deadAt = now;
                _reviveAt = 0;
                _deaths++;
                _pendingHit = false;
                _noDmgHits = 0;
                _aliveAt = 0;
                if (Role == ROLE_QUEST && _state == S_DO && QuestType == DailyMobDb.T_GOLD && !_farmGold && Profile.DailyGoldWay == 0 && IsLowGoldForDrop(me))
                {
                    _farmGold = true;
                    SetupGoldFarm(me);
                }
            }
            long waitMs = System.Math.Clamp(Profile.DailyDeadWaitSec > 0 ? Profile.DailyDeadWaitSec : 5, 1, 60) * 1000L;
            if (now - _deadAt < waitMs) { SetNote("DEAD", "Chờ hồi sinh..."); return true; }
            if (_reviveAt != 0 && now - _reviveAt < 15000L) return true;
            _reviveAt = now;
            if (Profile.DailyReviveMode == 1) Service.gI().wakeUpFromDead();
            else Service.gI().returnTownFromDead();
            _spotArrive = 0;
            _zoneTries = 0;
            return true;
        }

        private void OnRevived(Char me, long now)
        {
            _aliveAt = now;
            long took = _reviveAt > 0 ? (now - _reviveAt) : 0L;
            long prevGold = _goldAtHit;
            long drop = prevGold >= 0 ? (prevGold - me.xu) : 0L;
            bool wasDrop = prevGold >= 0;
            _goldAtHit = -1;
            if (took > 12000L) TriggerLagRest(now, "hồi sinh chậm");
            bool goldRole = Role == ROLE_GOLD || (Role == ROLE_QUEST && _state == S_DO && QuestType == DailyMobDb.T_GOLD && !_farmGold);
            if (!wasDrop || !goldRole) return;
            if (drop > 0) { _noDropDeaths = 0; return; }
            if (prevGold < 50000L) return;
            if (++_noDropDeaths >= 2)
            {
                _noDropServers.Add(GetServerKey());
                if (Role == ROLE_QUEST) { _farmGold = true; SetupGoldFarm(me); }
            }
        }

        private bool WaitAfterRevive(Char me, long now, int targetMap)
        {
            if (_aliveAt == 0) return false;
            if (now - _aliveAt < 2000L) { SetNote("BUFF", "Chờ 2s ổn định..."); return true; }
            _aliveAt = 0;
            if (TileMap.mapID != targetMap && me.cFlag == 8 && Role != ROLE_CLONE && Profile.DailyTravelBean && GameOps.HpPercent < 30 && GameOps.CanUseBeanNow())
                GameOps.UseBean();
            return false;
        }

        public static bool ShouldEatBeanInTick(bool isSelfDropGold, int hpPct, int mpPct, int beanPct)
        {
            int pct = beanPct > 0 ? beanPct : 20;
            if (isSelfDropGold) return mpPct <= 5;
            return hpPct <= pct || mpPct <= pct;
        }

        public static bool ShouldSnapFloor(int targetY, int floorY, int rangeY)
            => floorY > 0 && System.Math.Abs(floorY - targetY) <= System.Math.Max(24, rangeY - 16);

        private void ConsumeDailyBean(Char me, long now, bool isSelfDropGold = false)
        {
            if (GameOps.IsDead || now - _beanAt < 2500L) return;
            if (ShouldEatBeanInTick(isSelfDropGold, GameOps.HpPercent, GameOps.MpPercent, Profile.DailyBeanPct) && GameOps.CanUseBeanNow())
            {
                _beanAt = now;
                GameOps.UseBean();
            }
        }

        private void PerformSelfDropHit(Char me, long now, string why)
        {
            if (!EnsureBlackFlag(me, now)) { SetNote("QUEST", "Bật cờ đen (" + why + ")"); return; }
            if (now - _flagSeenAt < 1000L || now - _hitAt < 1000L) return;
            if (_pendingHit)
            {
                if (me.cHP < _hitHp) { _pendingHit = false; _noDmgHits = 0; }
                else if (now - _hitAt < 2500L) return;
                else { _pendingHit = false; if (++_noDmgHits >= 3) { TriggerLagRest(now, "3 đòn không tụt HP"); return; } }
            }
            long gameNow = mSystem.currentTimeMillis();
            Skill s = ChooseAttackSkill(me, gameNow);
            if (s == null) return;
            _hitAt = now;
            if (me.myskill != s) { me.myskill = s; Service.gI().selectSkill(s.template.id); }
            s.lastTimeUseThisSkill = gameNow;
            _pendingHit = true;
            _hitHp = me.cHP;
            if (_goldAtHit < 0) _goldAtHit = me.xu;
            _targetVec.removeAllElements();
            _targetVec.addElement(me);
            _emptyVec.removeAllElements();
            Service.gI().sendPlayerAttack(_emptyVec, _targetVec, 2);
            RecordHit(now, me.cName ?? "Self", s.template?.name ?? "");
            SetNote("QUEST", "Nhả vàng (" + why + ", lượt " + _deaths + ")");
        }

        private void AttackMob(Char me, Mob m, long now)
        {
            if (me.isFreez || me.blindEff || me.sleepEff) return;
            long gameNow = mSystem.currentTimeMillis();
            Skill s = ChooseAttackSkill(me, gameNow);
            Skill rangeSkill = s ?? me.myskill;
            int rx = rangeSkill != null ? System.Math.Max(70, rangeSkill.dx * 3 / 2) : 85;
            int ry = rangeSkill != null ? System.Math.Max(70, rangeSkill.dy + 30) : 85;
            if (System.Math.Abs(me.cx - m.x) > rx || System.Math.Abs(me.cy - m.y) > ry)
            {
                if (now - _moveAt > 65L)
                {
                    _moveAt = now;
                    bool snap = ShouldSnapFloor(m.y, GameOps.FindFloorY(m.x, m.y), ry);
                    GameOps.TeleportTo(m.x, m.y, snapFloor: snap);
                }
                if (System.Math.Abs(me.cx - m.x) > rx || System.Math.Abs(me.cy - m.y) > ry)
                    return;
            }
            if (s == null || now - _hitAt < 180L) return;
            _hitAt = now;
            me.cdir = m.x >= me.cx ? 1 : -1;
            me.mobFocus = m;
            if (me.myskill != s) { me.myskill = s; Service.gI().selectSkill(s.template.id); }
            s.lastTimeUseThisSkill = gameNow;
            _targetVec.removeAllElements();
            _targetVec.addElement(m);
            _emptyVec.removeAllElements();
            Service.gI().sendPlayerAttack(_targetVec, _emptyVec, 1);
            string mName = (Mob.arrMobTemplate != null && m.templateId >= 0 && m.templateId < Mob.arrMobTemplate.Length)
                ? (Mob.arrMobTemplate[m.templateId]?.name ?? _qMobName)
                : _qMobName;
            RecordHit(now, mName, s.template?.name ?? "");
        }

        private void AttackChar(Char me, Char target, long now)
        {
            if (me.isFreez || me.blindEff || me.sleepEff) return;
            long gameNow = mSystem.currentTimeMillis();
            Skill s = ChooseAttackSkill(me, gameNow);
            Skill rangeSkill = s ?? me.myskill;
            int rx = rangeSkill != null ? System.Math.Max(70, rangeSkill.dx * 3 / 2) : 85;
            int ry = rangeSkill != null ? System.Math.Max(70, rangeSkill.dy + 30) : 85;
            if (System.Math.Abs(me.cx - target.cx) > rx || System.Math.Abs(me.cy - target.cy) > ry)
            {
                if (now - _moveAt > 65L)
                {
                    _moveAt = now;
                    bool snap = ShouldSnapFloor(target.cy, GameOps.FindFloorY(target.cx, target.cy), ry);
                    GameOps.TeleportTo(target.cx, target.cy, snapFloor: snap);
                }
                if (System.Math.Abs(me.cx - target.cx) > rx || System.Math.Abs(me.cy - target.cy) > ry)
                    return;
            }
            if (s == null || now - _hitAt < 220L) return;
            _hitAt = now;
            me.cdir = target.cx >= me.cx ? 1 : -1;
            me.charFocus = target;
            if (me.myskill != s) { me.myskill = s; Service.gI().selectSkill(s.template.id); }
            s.lastTimeUseThisSkill = gameNow;
            _targetVec.removeAllElements();
            _targetVec.addElement(target);
            _emptyVec.removeAllElements();
            Service.gI().sendPlayerAttack(_emptyVec, _targetVec, 2);
            RecordHit(now, target.cName ?? "Target", s.template?.name ?? "");
        }

        private Skill ChooseAttackSkill(Char me, long gameNowMs)
        {
            if (me?.vSkill == null) return null;
            for (int k = 0; k < BasicAttackSkillIds.Length; k++)
            {
                int id = BasicAttackSkillIds[k];
                for (int i = 0; i < me.vSkill.size(); i++)
                {
                    Skill s = me.vSkill.elementAt(i) as Skill;
                    if (s?.template != null && s.template.id == id && IsDailySkillReady(me, s, gameNowMs))
                        return s;
                }
            }
            for (int i = 0; i < me.vSkill.size(); i++)
            {
                Skill s = me.vSkill.elementAt(i) as Skill;
                if (s?.template == null || s.template.type == 2 || s.template.type == 3 || s.template.type == 4) continue;
                int tid = s.template.id;
                if (tid == 6 || tid == 7 || tid == 8 || tid == 12 || tid == 13 || tid == 14 || tid == 19 || tid == 20 || tid == 21 || tid == 22 || tid == 23)
                    continue;
                if (IsDailySkillReady(me, s, gameNowMs))
                    return s;
            }
            return null;
        }

        private static bool IsDailySkillReady(Char me, Skill s, long gameNowMs)
        {
            if (s == null || s.paintCanNotUseSkill) return false;
            long needMana = s.template.manaUseType == 1 ? (me.cMPFull * s.manaUse / 100L) : s.manaUse;
            if (me.cMP < needMana) return false;
            long cd = System.Math.Max(180L, (long)s.coolDown);
            return gameNowMs - s.lastTimeUseThisSkill >= cd;
        }

        private bool TryPickGoldOnGround(Char me, long now, bool allowAnyOwner)
        {
            MyVector v = GameScr.vItemMap;
            if (v == null || v.size() == 0) return false;
            ItemMap best = null;
            int bestD = int.MaxValue;
            for (int i = 0; i < v.size(); i++)
            {
                ItemMap it = v.elementAt(i) as ItemMap;
                if (it?.template == null || !DailyMobDb.IsGoldTemplate(it.template)) continue;
                bool mine = it.playerId == me.charID || it.playerId == -1 || it.playerId == 0;
                if (!allowAnyOwner && !mine) continue;
                if (_goldBlockAt.TryGetValue(it.itemMapID, out long bAt) && now - bAt < (mine ? 8000L : 2000L)) continue;
                if (_goldTryAt.TryGetValue(it.itemMapID, out long tAt) && now - tAt < (mine ? 900L : 2000L)) continue;
                int ix = it.xEnd != 0 ? it.xEnd : it.x;
                int iy = it.yEnd != 0 ? it.yEnd : it.y;
                int d = System.Math.Abs(me.cx - ix) + System.Math.Abs(me.cy - iy);
                if (d < bestD) { bestD = d; best = it; }
            }
            if (best == null) return false;
            int bx = best.xEnd != 0 ? best.xEnd : best.x;
            int by = best.yEnd != 0 ? best.yEnd : best.y;
            if (System.Math.Abs(me.cx - bx) > 48 || System.Math.Abs(me.cy - by) > 48)
            {
                if (now - _moveAt > 65L) { _moveAt = now; GameOps.TeleportTo(bx, by, snapFloor: true); }
                if (System.Math.Abs(me.cx - bx) > 48 || System.Math.Abs(me.cy - by) > 48)
                    return true;
            }
            _goldTryCount.TryGetValue(best.itemMapID, out int tries);
            if (++tries >= 5) { _goldTryCount.Remove(best.itemMapID); _goldBlockAt[best.itemMapID] = now; }
            else _goldTryCount[best.itemMapID] = tries;
            _goldTryAt[best.itemMapID] = now;
            _lastGoldItem = best.itemMapID;
            _lastGoldAt = now;
            _xuAtPick = me.xu;
            _xuPickWatchAt = now;
            _goldPicks++;
            Service.gI().pickItem(best.itemMapID);
            return true;
        }

        private bool MoveToSpot(int map, int zone, long now)
        {
            if (map < 0) return false;
            if (map != _lastMoveMap || zone != _lastMoveZone)
            {
                _lastMoveMap = map;
                _lastMoveZone = zone;
                _spotArrive = TileMap.mapID == map ? now : 0;
                _zoneTries = 0;
                _zoneGiveUp = false;
            }
            if (TileMap.mapID != map) { GoMap(map, now); return false; }
            if (_spotArrive == 0) _spotArrive = now;
            if (zone >= 0 && TileMap.zoneID != zone && !_zoneGiveUp)
            {
                if (now - _spotArrive < 500L) return false;
                if (_zoneTries >= 4 && now - _zoneTryAt > 12000L) { _zoneGiveUp = true; return false; }
                if (now - _zoneTryAt >= 2500L)
                {
                    _zoneTries++;
                    _zoneTryAt = now;
                    Service.gI().requestChangeZone(zone, -1);
                }
                return false;
            }
            return true;
        }

        private void GoMap(int map, long now)
        {
            if (MapRouter.Instance.IsBusy || now - _goAt < 700L || now - _mapEnteredAt < 400L) return;
            _goAt = now;
            MapRouter.Instance.GoTo(map);
        }

        private bool EnsureBlackFlag(Char me, long now)
        {
            if (me.cFlag == 8) { if (_flagSeenAt == 0) _flagSeenAt = now; return true; }
            _flagSeenAt = 0;
            if (now - _flagAt > 3000L) { _flagAt = now; _usedFlag = true; Service.gI().getFlag(1, 8); }
            return false;
        }

        private void DropFlagIfUsed()
        {
            if (!_usedFlag) return;
            _usedFlag = false;
            try { Service.gI().getFlag(1, 0); } catch { }
        }

        private bool RunKiRefillAtHome(Char me, long now)
        {
            if (me.cMPFull <= 0 || GameOps.HasBeanInBag()) { _refillGoing = false; _refillEnterHomeAt = 0; return false; }
            int home = 21 + SafeGender(me);
            if (TileMap.mapID == home)
            {
                if (_refillEnterHomeAt == 0) _refillEnterHomeAt = now;
                if (now - _lastChickenPickAt >= 1000L)
                {
                    _lastChickenPickAt = now;
                    Service.gI().pickItem(-1);
                }
                if (GameOps.MpPercent >= 80 || now - _refillEnterHomeAt > 6000L)
                {
                    _refillGoing = false;
                    _refillEnterHomeAt = 0;
                    _refillCooldownUntil = now + 60000L;
                    return false;
                }
                SetNote("BUFF", "Hồi KI tại nhà...");
                return _refillGoing;
            }
            if (!_refillGoing && now < _refillCooldownUntil) return false;
            if (!_refillGoing && GameOps.MpPercent >= 5) return false;
            _refillGoing = true;
            GoMap(home, now);
            SetNote("BUFF", "Hết KI -> về nhà");
            return true;
        }
    }
}
