using System;
using Mod.Core;
using ModKit;

namespace Mod.Daily
{
    /// <summary>
    /// Hội thoại nhận / xem chi tiết / trả thưởng / hủy nhiệm vụ tại NPC Bò Mộng (Map 47).
    /// Tách riêng để DailyEngine gọn dưới 600 dòng và nhịp bấm menu nhanh chuẩn Mod PC.
    /// </summary>
    public sealed partial class DailyEngine
    {
        private void CheckNpcStuckWatchdog(long now)
        {
            int npcMap = Profile.DailyNpcMap > 0 ? Profile.DailyNpcMap : 47;
            if ((_state != S_NPC && _state != S_WAIT) || TileMap.mapID != npcMap) { _npcSince = 0; return; }
            if (_npcSince == 0) _npcSince = now;
            if (Profile.DailyNpcStuckSec <= 0) return;
            long lim = System.Math.Max(30, Profile.DailyNpcStuckSec) * 1000L;
            if (now - _npcSince <= lim) return;
            LogDaily("Kẹt ở Bò Mộng quá " + (lim / 1000L) + "s -> thử lại");
            CloseMenuSafe();
            MapRouter.Instance.Cancel();
            _npcSince = 0;
            _complete = false;
            _backoffUntil = now + 2500L;
            StartTalk(G_ACCEPT, now);
        }

        private void StartTalk(int g, long now)
        {
            int npcMap = Profile.DailyNpcMap > 0 ? Profile.DailyNpcMap : 47;
            if ((_state != S_NPC && _state != S_WAIT) || TileMap.mapID != npcMap)
                _npcSince = TileMap.mapID == npcMap ? now : 0;
            _goal = g;
            _state = S_NPC;
            _stateAt = now;
            _openAt = 0;
            _pickAt = now - 2000L;
            _opens = 0;
            _talkFails = 0;
        }

        private void TalkToBoMong(Char me, long now)
        {
            int map = Profile.DailyNpcMap > 0 ? Profile.DailyNpcMap : 47;
            int npcId = Profile.DailyNpcId > 0 ? Profile.DailyNpcId : 17;
            if (TileMap.mapID != map)
            {
                CloseMenuSafe();
                GoMap(map, now);
                SetNote("TRAVEL", "Bay tới Bò Mộng (" + GoalName[_goal] + ")");
                return;
            }
            if (_npcSince == 0) _npcSince = now;
            Npc npc = GameOps.FindNpc(npcId);
            if (npc == null)
            {
                SetNote("QUEST", "Tìm NPC Bò Mộng...");
                return;
            }
            if (System.Math.Abs(me.cx - npc.cx) > 60 || System.Math.Abs(me.cy - npc.cy) > 60)
            {
                if (now - _teleAt > 65L)
                {
                    _teleAt = now;
                    GameOps.TeleportTo(npc.cx, npc.cy, snapFloor: true);
                }
                SetNote("QUEST", "Lại gần Bò Mộng...");
                return;
            }
            bool menuShown = GameCanvas.menu != null && GameCanvas.menu.showMenu && GameCanvas.menu.menuItems != null && GameCanvas.menu.menuItems.size() > 0;
            if (!menuShown)
            {
                if (ChatPopup.currChatPopup != null && now - _pickAt >= 350L)
                {
                    _pickAt = now;
                    if (ChatPopup.currChatPopup.cmdNextLine != null) ChatPopup.currChatPopup.cmdNextLine.performAction();
                    else ChatPopup.currChatPopup = null;
                    return;
                }
                if (now - _pickAt < 950L) return;
                if (now - _openAt > 1800L)
                {
                    if (_opens >= 5) { TalkFail(now, "Bò Mộng không mở menu"); return; }
                    _openAt = now;
                    _opens++;
                    me.npcFocus = npc;
                    Service.gI().openMenu(npcId);
                }
                SetNote("QUEST", "Nói chuyện Bò Mộng (" + GoalName[_goal] + ")");
                return;
            }
            if (now - _pickAt < 380L) return;
            MyVector items = GameCanvas.menu.menuItems;
            string[] caps = new string[items.size()];
            for (int i = 0; i < items.size(); i++)
            {
                Command c = items.elementAt(i) as Command;
                caps[i] = DailyMobDb.FoldVietnamese(GameOps.GetCommandText(c));
            }

            int idx = -1, what = 0;
            int claim = FindMenuIndex(caps, "nhanthuong");
            int cancel = FindMenuIndex(caps, "huynhiemvu");
            if (cancel < 0) cancel = FindMenuIndex(caps, "huynv");
            int lvl = FindLevelMenuIndex(caps, Profile.DailyLevel);
            int detail = FindMenuIndex(caps, "chitietnhiemvu");
            int menu = FindMenuIndex(caps, "nhiemvuhangngay");
            if (menu < 0) menu = FindMenuIndex(caps, "hangngay");
            int confirm = FindMenuIndex(caps, "dongy");
            if (confirm < 0) confirm = FindMenuIndex(caps, "ok");

            if (_goal == G_CANCEL)
            {
                if (cancel >= 0) { idx = cancel; what = 2; }
                else if (claim >= 0) { idx = claim; what = 1; }
                else if (menu >= 0) { idx = menu; what = 5; }
                else if (lvl >= 0 || detail >= 0) { _complete = false; _goal = G_ACCEPT; idx = detail >= 0 ? detail : lvl; what = detail >= 0 ? 4 : 3; }
                else if (confirm >= 0) { idx = confirm; what = 6; }
            }
            else
            {
                if (claim >= 0) { idx = claim; what = 1; }
                else if (_goal == G_ACCEPT && detail >= 0) { idx = detail; what = 4; }
                else if (_goal == G_ACCEPT && lvl >= 0) { idx = lvl; what = 3; }
                else if (menu >= 0) { idx = menu; what = 5; }
                else if (_goal == G_CLAIM && (detail >= 0 || lvl >= 0)) { _complete = false; _goal = G_ACCEPT; idx = detail >= 0 ? detail : lvl; what = detail >= 0 ? 4 : 3; }
            }

            if (idx < 0) { CloseMenuSafe(); TalkFail(now, "Menu thiếu dòng cần"); return; }

            GameCanvas.menu.menuSelectedItem = idx;
            Service.gI().confirmMenu((short)npcId, (sbyte)idx);
            CloseMenuSafe();
            _pickAt = now;
            _openAt = now;
            _opens = 0;

            if (what == 1)
            {
                DoneCount++;
                _complete = false;
                QuestType = DailyMobDb.T_NONE;
                QuestSummary = "";
                ProgDone = -1;
                ProgNeed = -1;
                TargetMob = "";
                _goal = G_ACCEPT;
                LogDaily("Nhận thưởng thành công (xong " + DoneCount + " NV)");
                _bridge.SendEvent("daily_quest_done", "Hoàn thành NV Bò Mộng #" + DoneCount);
            }
            else if (what == 2)
            {
                CancelCount++;
                QuestType = DailyMobDb.T_NONE;
                QuestSummary = "";
                ProgDone = -1;
                ProgNeed = -1;
                TargetMob = "";
                _goal = G_ACCEPT;
            }
            else if (what == 3 || what == 4)
            {
                _state = S_WAIT;
                _waitAt = now;
            }
        }

        private void TalkFail(long now, string why)
        {
            _opens = 0;
            _openAt = now;
            if (++_talkFails >= 3)
            {
                LogDaily(why + " (3 lần) -> chờ 30s");
                _backoffUntil = now + 30000L;
                _talkFails = 0;
            }
        }

        private void WaitQuestText(long now)
        {
            if (now - _waitAt < 5000L) { SetNote("QUEST", "Chờ máy chủ báo nhiệm vụ..."); return; }
            if (++_waitTries >= 4) { _waitTries = 0; _backoffUntil = now + 30000L; }
            StartTalk(_goal, now);
        }

        private static int FindMenuIndex(string[] caps, string kw)
        {
            for (int i = 0; i < caps.Length; i++)
                if (!string.IsNullOrEmpty(caps[i]) && caps[i].Contains(kw, StringComparison.Ordinal)) return i;
            return -1;
        }

        private static int FindLevelMenuIndex(string[] caps, int level)
        {
            int lv = (level >= 0 && level < DailyMobDb.LevelFold.Length) ? level : 2;
            string w = DailyMobDb.LevelFold[lv];
            for (int i = 0; i < caps.Length; i++)
                if (StripLevelPrefix(caps[i]) == w) return i;
            for (int i = 0; i < caps.Length; i++)
            {
                string c = StripLevelPrefix(caps[i]);
                if (c.StartsWith(w, StringComparison.Ordinal) && c.Length > w.Length && !char.IsLetter(c[w.Length])) return i;
            }
            return -1;
        }

        private static string StripLevelPrefix(string cap)
        {
            string c = cap ?? "";
            string[] prefixes = { "nhiemvu", "muc", "cap", "do" };
            for (int i = 0; i < prefixes.Length; i++)
                if (c.StartsWith(prefixes[i], StringComparison.Ordinal) && c.Length > prefixes[i].Length + 1)
                    c = c.Substring(prefixes[i].Length);
            return c;
        }

        private static void CloseMenuSafe()
        {
            try
            {
                if (GameCanvas.menu != null) GameCanvas.menu.showMenu = false;
                InfoDlg.hide();
                ChatPopup.currChatPopup = null;
            }
            catch { }
        }
    }
}
