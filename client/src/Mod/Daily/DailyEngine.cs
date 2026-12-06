using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mod.Core;
using ModKit;

namespace Mod.Daily
{
    /// <summary>
    /// FSM Auto Nhiệm Vụ Bò Mộng 24/7 (3 vai trò: Acc Làm NV, Acc Phụ Nhả Vàng, Acc Phụ Clone).
    /// </summary>
    public sealed partial class DailyEngine
    {
        public const int ROLE_QUEST = 0;
        public const int ROLE_GOLD = 1;
        public const int ROLE_CLONE = 2;

        private const int S_IDLE = 0;
        private const int S_NPC = 1;
        private const int S_WAIT = 2;
        private const int S_DO = 3;
        private const int S_DAYDONE = 4;

        private const int G_ACCEPT = 0;
        private const int G_CLAIM = 1;
        private const int G_CANCEL = 2;

        private static readonly string[] GoalName = { "nhận nhiệm vụ", "nhận thưởng", "hủy nhiệm vụ" };
        private static readonly Regex PercentRegex = new Regex(@"\((\d{1,3})%\)");
        private static readonly Regex TargetCountRegex = new Regex(@"(?:ha|danhbai|tieudiet|giet)([0-9][0-9.,]*)");
        private static readonly Regex PickedGoldRegex = new Regex(@"(?:nhanduoc|nhatduoc|duoc)([0-9][0-9.,]*)(trieu|tr|k)?vang");

        private readonly DailyBridge _bridge;
        private readonly object _textLock = new object();
        private readonly Queue<string> _textQueue = new Queue<string>();
        private readonly Random _rng = new Random();
        private readonly HashSet<string> _noDropServers = new HashSet<string>();

        public DailyProfile Profile = new DailyProfile();
        public int Role = ROLE_QUEST;
        public int QuestType = DailyMobDb.T_NONE;
        public string QuestSummary = "";
        public int DoneCount;
        public int CancelCount;
        public long ProgDone = -1;
        public long ProgNeed = -1;
        public string DoneDay = "";
        public string FsmLabel = "IDLE";
        public string StatusNote = "Chờ vào game";
        public bool HelperReady;
        public int HelperMap = -1;
        public int HelperZone = -1;
        public string DispatchPeer = "";
        public string DispatchClients = "";

        private int _state = S_IDLE;
        private int _goal = G_ACCEPT;
        private string _countDay = "";
        private long _stateAt, _openAt, _pickAt, _teleAt, _goAt, _waitAt, _backoffUntil, _npcSince, _questAt;
        private long _lastServerGoldProgAt, _cancelBurstAt, _mapEnteredAt;
        private int _opens, _waitTries, _talkFails, _cancelBurst, _lastMapTracked = -1;
        private bool _complete;
        private string _lastProgressText = "";
        private string _lastLogLine = "";

        private int _qMap = -1, _qZone = -1;
        private HashSet<int> _qMobs;
        private string _qMobName = "";
        private long _noMobAt, _lastMobZoneAskAt;
        private bool _zoneChecked, _waitingMobZoneSwitch;

        private int _spotMap = -1, _spotZone = -1, _lastMoveMap = -1, _lastMoveZone = -1;
        private long _spotArrive, _zoneTryAt, _flagAt, _hitAt, _moveAt, _deadAt, _reviveAt, _helperWaitAt, _helperSpotWaitAt;
        private int _zoneTries, _deaths, _noDmgHits, _restStreak, _noDropDeaths;
        private bool _zoneGiveUp, _usedFlag, _fallbackSelf, _pendingHit, _farmGold;
        private long _aliveAt, _flagSeenAt, _restUntil, _lastRestEnd, _hitHp = -1, _goldAtHit = -1, _beanAt, _questNeed;
        private long _xuAtPick = -1, _xuPickWatchAt, _lastGoldAt;
        private int _lastGoldItem = -1, _goldPicks, _killCount;
        private long _killAt;
        private Char _killTarget;

        private int _thiefIdx = -1, _thiefQi, _thiefAsks, _thiefZoneTries, _thiefStuckId;
        private long _thiefMapAt, _thiefZoneAt, _thiefSeenAt, _thiefAskAt, _thiefInZoneAt, _thiefStuckAt, _thiefStuckBlockUntil;
        private long _refillEnterHomeAt, _refillCooldownUntil, _lastChickenPickAt;
        private int[] _thiefQueue, _thiefQueueN;
        private volatile bool _wantThiefZones;
        private volatile int[][] _thiefZoneReply;
        private bool _refillGoing;

        private readonly Dictionary<int, long> _goldTryAt = new Dictionary<int, long>();
        private readonly Dictionary<int, long> _goldBlockAt = new Dictionary<int, long>();
        private readonly Dictionary<int, int> _goldTryCount = new Dictionary<int, int>();

        public DailyEngine(DailyBridge bridge)
        {
            _bridge = bridge;
        }

        public string QuestTypeKey => (QuestType >= 0 && QuestType < DailyMobDb.TypeKey.Length) ? DailyMobDb.TypeKey[QuestType] : "";

        public string NeedRole
        {
            get
            {
                if (Role != ROLE_QUEST || _state != S_DO) return "";
                if (QuestType == DailyMobDb.T_GOLD && Profile.DailyGoldWay == 1 && !_fallbackSelf && !_farmGold) return "gold";
                if (QuestType == DailyMobDb.T_KILL) return "kill";
                return "";
            }
        }

        public string SpotTag => (Role != ROLE_QUEST && HelperReady && HelperMap >= 0 && HelperZone >= 0) ? (HelperMap + "|" + HelperZone) : "";

        public void ApplyProfileJson(JsonElement el)
        {
            Profile.ApplyJson(el);
            ModConfig.GameSpeed = (float)System.Math.Clamp(Profile.GameSpeed, 1.0, 4.0);
            ModConfig.TargetFps = System.Math.Clamp(Profile.TargetFps, 8, 60);
            if (Profile.BlackScreenVps) EcoRender.Apply(EcoMode.Blackout);
        }

        public void SyncAccountConfig(int role, string doneDate)
        {
            int nr = (role >= ROLE_QUEST && role <= ROLE_CLONE) ? role : ROLE_QUEST;
            if (nr != Role)
            {
                Role = nr;
                LeaveQuest();
                _state = S_IDLE;
                HelperReady = false;
            }
            DoneDay = doneDate ?? "";
            if (string.IsNullOrEmpty(DoneDay) && _state == S_DAYDONE)
                _state = S_IDLE;
        }

        public void SetDispatch(string peer, string clients)
        {
            DispatchPeer = peer ?? "";
            DispatchClients = clients ?? "";
        }

        public void RequestQuietZoneSwitch()
        {
            _waitingMobZoneSwitch = true;
            try { Service.gI().openUIZone(); } catch { }
        }

        public void EnqueueServerText(string raw)
        {
            if (string.IsNullOrEmpty(raw) || !Profile.DailyEnabled) return;
            lock (_textLock)
            {
                if (_textQueue.Count > 60) _textQueue.Dequeue();
                _textQueue.Enqueue(raw);
            }
        }

        public void OnProgressText(sbyte id, string text, short timeSec)
        {
            if (string.IsNullOrEmpty(text) || !Profile.DailyEnabled || Role != ROLE_QUEST) return;
            string fo = DailyMobDb.FoldVietnamese(text);
            bool matchKw = fo.Contains("nhiemvuhangngay", StringComparison.Ordinal) || fo.Contains("bomong", StringComparison.Ordinal) ||
                (QuestType != DailyMobDb.T_NONE && ((fo.Contains("nhat", StringComparison.Ordinal) && fo.Contains("vang", StringComparison.Ordinal)) ||
                 fo.Contains("antrom", StringComparison.Ordinal) || fo.Contains("danhbai", StringComparison.Ordinal) ||
                 (QuestType == DailyMobDb.T_MOB && (fo.Contains("ha", StringComparison.Ordinal) || fo.Contains("tieudiet", StringComparison.Ordinal))) ||
                 (QuestType == DailyMobDb.T_KILL && fo.Contains("nguoi", StringComparison.Ordinal))));
            if (!matchKw || string.Equals(text, _lastProgressText, StringComparison.Ordinal)) return;
            _lastProgressText = text;
            long now = Environment.TickCount64;

            long[] fr = DailyMobDb.ParseFraction(text);
            if (fr != null && (QuestType != DailyMobDb.T_KILL || fo.Contains("nguoi", StringComparison.Ordinal) || fo.Contains("danhbai", StringComparison.Ordinal)))
            {
                ProgDone = fr[0];
                ProgNeed = fr[1];
                _lastServerGoldProgAt = now;
            }
            else
            {
                long srvGold = DailyMobDb.ParseGoldNeed(fo);
                if (srvGold > 0)
                {
                    _questNeed = srvGold;
                    ProgNeed = srvGold;
                    if (ProgDone < 0) ProgDone = 0;
                    if (ProgDone > ProgNeed) ProgDone = ProgNeed;
                }
                Match pm = PercentRegex.Match(text);
                if (pm.Success && int.TryParse(pm.Groups[1].Value, out int pct) && pct >= 0 && pct <= 100)
                {
                    if (ProgNeed <= 0) ProgNeed = 100;
                    ProgDone = pct >= 100 ? ProgNeed : (ProgNeed * pct) / 100L;
                    _lastServerGoldProgAt = now;
                }
            }
            LogDaily("Tiến độ: " + OneLine(text));
        }

        public void OnZoneListReceived()
        {
            var scr = GameScr.gI();
            if (scr == null || scr.zones == null || scr.numPlayer == null) return;
            int len = System.Math.Min(scr.zones.Length, scr.numPlayer.Length);
            if (_wantThiefZones)
            {
                _wantThiefZones = false;
                int[] ids = new int[len], pl = new int[len], mx = new int[len];
                for (int i = 0; i < len; i++)
                {
                    ids[i] = i;
                    pl[i] = scr.numPlayer[i];
                    mx[i] = (scr.maxPlayer != null && i < scr.maxPlayer.Length) ? scr.maxPlayer[i] : 15;
                }
                _thiefZoneReply = new[] { ids, pl, mx };
                return;
            }
            if (_waitingMobZoneSwitch)
            {
                _waitingMobZoneSwitch = false;
                int minZone = Profile.DailyMobZoneMode == 0 ? ((TileMap.mapID >= 63 && TileMap.mapID <= 83) ? 1 : 2) : 0;
                int best = -1, minPl = int.MaxValue, fb = -1, fbMin = int.MaxValue;
                for (int i = 0; i < len; i++)
                {
                    if (i == TileMap.zoneID) continue;
                    int np = scr.numPlayer[i];
                    int mp = (scr.maxPlayer != null && i < scr.maxPlayer.Length) ? scr.maxPlayer[i] : 15;
                    if (mp > 0 && np >= mp) continue;
                    if (np < fbMin) { fbMin = np; fb = i; }
                    if (i < minZone) continue;
                    if (np == 0) { best = i; break; }
                    if (np < minPl) { minPl = np; best = i; }
                }
                if (best < 0) best = fb;
                if (best >= 0 && best != TileMap.zoneID)
                    try { Service.gI().requestChangeZone(best, -1); } catch { }
            }
        }

        public void Tick(long now)
        {
            if (ModConfig.Paused)
            {
                SetNote("PAUSED", "Tạm dừng");
                return;
            }
            if (!GameOps.InGame)
            {
                SetNote("LOGIN", "Đang vào game...");
                return;
            }
            if (!Profile.DailyEnabled)
            {
                SetNote("IDLE", "Chưa bật Auto Bò Mộng");
                return;
            }

            Char me = GameOps.Me;
            if (TileMap.mapID != _lastMapTracked)
            {
                _lastMapTracked = TileMap.mapID;
                _mapEnteredAt = now;
            }

            string today = DateTime.Now.ToString("yyyy-MM-dd");
            if (_countDay != today)
            {
                _countDay = today;
                DoneCount = 0;
                CancelCount = 0;
                if (!string.IsNullOrEmpty(DoneDay) && DoneDay != today)
                {
                    DoneDay = "";
                    if (_state == S_DAYDONE) _state = S_IDLE;
                }
            }

            DrainServerTexts(now);
            CloseQuestPopupIfNeeded(now);

            if (Role != ROLE_QUEST)
            {
                HelperTick(me, now);
                return;
            }

            HelperReady = false;
            if (DoneDay == today)
            {
                _state = S_DAYDONE;
                SetNote("DONE", "Hết NV Bò Mộng hôm nay (" + DoneCount + " xong)");
                return;
            }
            if (HandleDeath(me, now)) return;
            if (IsRestingFromLag(now)) return;
            ConsumeDailyBean(me, now);

            if (now < _backoffUntil)
            {
                long rem = (_backoffUntil - now + 999L) / 1000L;
                SetNote("BUFF", "Chờ nhịp an toàn " + rem + "s...");
                return;
            }

            if (MapRouter.Instance.IsBusy)
            {
                SetNote("TRAVEL", "Đang bay tới Map " + MapRouter.Instance.TargetMapId);
                return;
            }

            CheckNpcStuckWatchdog(now);

            switch (_state)
            {
                case S_IDLE:
                    StartTalk(G_ACCEPT, now);
                    break;
                case S_NPC:
                    TalkToBoMong(me, now);
                    break;
                case S_WAIT:
                    WaitQuestText(now);
                    break;
                case S_DO:
                    DoCurrentQuest(me, now);
                    break;
                case S_DAYDONE:
                    SetNote("DONE", "Hết NV hôm nay");
                    break;
            }
        }

        private void CheckNpcStuckWatchdog(long now)
        {
            if (_state != S_NPC && _state != S_WAIT) { _npcSince = 0; return; }
            if (_npcSince == 0) _npcSince = now;
            if (Profile.DailyNpcStuckSec <= 0) return;
            long lim = System.Math.Max(30, Profile.DailyNpcStuckSec) * 1000L;
            if (now - _npcSince <= lim) return;
            LogDaily("Kẹt ở Bò Mộng quá " + (lim / 1000L) + "s -> thử lại");
            CloseMenuSafe();
            MapRouter.Instance.Cancel();
            _npcSince = 0;
            _complete = false;
            _backoffUntil = now + 3000L;
            StartTalk(G_ACCEPT, now);
        }

        private void StartTalk(int g, long now)
        {
            if (_state != S_NPC && _state != S_WAIT) _npcSince = now;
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
                if (now - _teleAt > 800L)
                {
                    _teleAt = now;
                    GameOps.MoveTo(npc.cx, npc.cy, true);
                }
                SetNote("QUEST", "Lại gần Bò Mộng...");
                return;
            }
            bool menuShown = GameCanvas.menu != null && GameCanvas.menu.showMenu && GameCanvas.menu.menuItems != null && GameCanvas.menu.menuItems.size() > 0;
            if (!menuShown)
            {
                if (ChatPopup.currChatPopup != null && now - _pickAt >= 750L)
                {
                    _pickAt = now;
                    if (ChatPopup.currChatPopup.cmdNextLine != null) ChatPopup.currChatPopup.cmdNextLine.performAction();
                    else ChatPopup.currChatPopup = null;
                    return;
                }
                if (now - _pickAt < 2200L) return;
                if (now - _openAt > 3500L)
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
            if (now - _pickAt < 900L) return;
            MyVector items = GameCanvas.menu.menuItems;
            string[] caps = new string[items.size()];
            for (int i = 0; i < items.size(); i++)
            {
                Command c = items.elementAt(i) as Command;
                caps[i] = DailyMobDb.FoldVietnamese(c?.caption ?? "");
            }

            int idx = -1, what = 0;
            int claim = FindMenuIndex(caps, "nhanthuong");
            int cancel = FindMenuIndex(caps, "huynhiemvu");
            if (cancel < 0) cancel = FindMenuIndex(caps, "huynv");
            int lvl = FindLevelMenuIndex(caps, Profile.DailyLevel);
            int detail = FindMenuIndex(caps, "chitietnhiemvu");
            int menu = FindMenuIndex(caps, "nhiemvuhangngay");
            if (menu < 0) menu = FindMenuIndex(caps, "hangngay");

            if (_goal == G_CANCEL)
            {
                if (cancel >= 0) { idx = cancel; what = 2; }
                else if (claim >= 0) { idx = claim; what = 1; }
                else if (menu >= 0) { idx = menu; what = 5; }
                else if (lvl >= 0 || detail >= 0) { _complete = false; _goal = G_ACCEPT; idx = detail >= 0 ? detail : lvl; what = detail >= 0 ? 4 : 3; }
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
                LogDaily(why + " (3 lần) -> chờ 60s");
                _backoffUntil = now + 60000L;
                _talkFails = 0;
            }
        }

        private void WaitQuestText(long now)
        {
            if (now - _waitAt < 7000L) { SetNote("QUEST", "Chờ máy chủ báo nhiệm vụ..."); return; }
            if (++_waitTries >= 4) { _waitTries = 0; _backoffUntil = now + 60000L; }
            StartTalk(_goal, now);
        }

        private void DrainServerTexts(long now)
        {
            while (true)
            {
                string raw = null;
                lock (_textLock)
                {
                    if (_textQueue.Count == 0) break;
                    raw = _textQueue.Dequeue();
                }
                if (!string.IsNullOrEmpty(raw)) HandleServerText(raw, now);
            }
        }

        private void HandleServerText(string raw, long now)
        {
            string f = DailyMobDb.FoldVietnamese(raw);
            if (f.Length == 0) return;

            if (f.Contains("baotri", StringComparison.Ordinal))
            {
                if (f.Contains("1phut", StringComparison.Ordinal) || f.Contains("dangbaotri", StringComparison.Ordinal))
                    _bridge.SendEvent("server_maintenance", "imminent|" + OneLine(raw));
                else
                    _bridge.SendEvent("maint_notice", OneLine(raw));
                return;
            }

            bool related = f.Contains("nhiemvu", StringComparison.Ordinal) || f.Contains("bomong", StringComparison.Ordinal) ||
                           f.Contains("khongthenhat", StringComparison.Ordinal) || f.Contains("khuvucnay", StringComparison.Ordinal) ||
                           f.Contains("khuvucdaday", StringComparison.Ordinal) || f.Contains("antrom", StringComparison.Ordinal) ||
                           f.Contains("hoanthanh", StringComparison.Ordinal);
            if (!related)
            {
                if (_state == S_DO && QuestType == DailyMobDb.T_GOLD && f.Contains("vang", StringComparison.Ordinal))
                    TryAddGoldProgressFromText(raw, f, now);
                return;
            }

            if (Role != ROLE_QUEST) return;

            if ((f.Contains("hetnhiemvu", StringComparison.Ordinal) || f.Contains("hetluotnhiemvu", StringComparison.Ordinal) || f.Contains("hetluotnhan", StringComparison.Ordinal)) &&
                (f.Contains("homnay", StringComparison.Ordinal) || f.Contains("ngaymai", StringComparison.Ordinal) || f.Contains("trongngay", StringComparison.Ordinal) || f.Contains("hangngay", StringComparison.Ordinal)))
            {
                MarkDayDone(now);
                return;
            }
            if (f.Contains("nhiemvudahoanthanh", StringComparison.Ordinal) || f.Contains("dahoanthanhnhiemvu", StringComparison.Ordinal) ||
                f.Contains("nhiemvuhoanthanh", StringComparison.Ordinal) || (f.Contains("hoanthanh", StringComparison.Ordinal) && f.Contains("bomong", StringComparison.Ordinal)))
            {
                bool hasClaim = f.Contains("bomong", StringComparison.Ordinal) || f.Contains("nhanthuong", StringComparison.Ordinal);
                long[] frDone = DailyMobDb.ParseFraction(raw);
                if (!hasClaim && frDone != null && frDone[1] > 0 && frDone[0] < frDone[1])
                {
                    ProgDone = frDone[0];
                    ProgNeed = frDone[1];
                    return;
                }
                if (ProgNeed > 0) ProgDone = ProgNeed;
                OnQuestComplete(now);
                return;
            }
            if (f.Contains("khuvucdaday", StringComparison.Ordinal))
            {
                if (_state == S_DO && QuestType == DailyMobDb.T_GOLD && Profile.DailyGoldZoneMode != 1)
                {
                    _spotZone = 2 + _rng.Next(13);
                    _zoneTries = 0;
                    _zoneGiveUp = false;
                }
                else if (_state == S_DO && (QuestType == DailyMobDb.T_MOB || _farmGold))
                {
                    RequestQuietZoneSwitch();
                }
                return;
            }
            if (f.Contains("khongthenhat", StringComparison.Ordinal))
            {
                if (_lastGoldItem >= 0 && now - _lastGoldAt < 3000L) _goldBlockAt[_lastGoldItem] = now;
                return;
            }
            if (f.Contains("chuathedenkhuvuc", StringComparison.Ordinal))
            {
                if (_state == S_DO && (QuestType == DailyMobDb.T_MOB || QuestType == DailyMobDb.T_THIEF))
                    CancelQuest(now, "chưa tới được map nhiệm vụ");
                return;
            }

            if (_state != S_WAIT && _state != S_NPC) return;
            int npcMap = Profile.DailyNpcMap > 0 ? Profile.DailyNpcMap : 47;
            if (TileMap.mapID != npcMap) return;
            if (f.Contains("nhiemvucuabanla", StringComparison.Ordinal) && !f.Contains("nhiemvucapdo", StringComparison.Ordinal) &&
                !f.Contains("thoigiannhannhiemvu", StringComparison.Ordinal) && !f.Contains("diadiem", StringComparison.Ordinal) && !f.Contains("bomong", StringComparison.Ordinal))
                return;

            if (f.Contains("thoigiannhannhiemvu", StringComparison.Ordinal) || f.Contains("nhiemvucapdo", StringComparison.Ordinal) ||
                f.Contains("nhiemvucuaban", StringComparison.Ordinal) || f.Contains("danglamnhiemvu", StringComparison.Ordinal) ||
                f.Contains("diadiem", StringComparison.Ordinal) || f.Contains("antrom", StringComparison.Ordinal) ||
                f.Contains("hanguoi", StringComparison.Ordinal) || f.Contains("danhbai", StringComparison.Ordinal) || f.Contains("nhatvang", StringComparison.Ordinal))
            {
                OnQuestTextReceived(raw, f, now);
            }
        }

        private void OnQuestTextReceived(string raw, string f, long now)
        {
            if (_state == S_NPC && _goal == G_CANCEL) return;
            int t = DailyMobDb.ClassifyQuestText(f);
            bool ongoing = (f.Contains("danglamnhiemvu", StringComparison.Ordinal) || f.Contains("chuahoanthanh", StringComparison.Ordinal)) &&
                           !f.Contains("thoigiannhannhiemvu", StringComparison.Ordinal) && !f.Contains("diadiem", StringComparison.Ordinal);
            if (ongoing && (_state == S_NPC || _state == S_WAIT))
            {
                if (t != DailyMobDb.T_NONE && !IsQuestTypeEnabled(t))
                {
                    QuestType = t;
                    QuestSummary = DailyMobDb.TypeName[t];
                    LeaveQuest();
                    _state = S_NPC;
                    _goal = G_CANCEL;
                    _pickAt = now;
                    CountCancelBurst(now);
                    return;
                }
                _state = S_NPC;
                _goal = G_ACCEPT;
                _pickAt = now;
                return;
            }
            if (t == DailyMobDb.T_NONE) return;
            if (_state == S_DO && t == QuestType && !_complete) return;

            CloseMenuSafe();
            _complete = false;
            QuestType = t;
            _questAt = now;
            QuestSummary = DailyMobDb.TypeName[t];

            if (!IsQuestTypeEnabled(t))
            {
                CancelQuest(now, "loại đã tắt");
                return;
            }
            if (!SetupQuest(t, raw, f, now)) return;
            ApplyInitialProgress(t, raw, f);
            _state = S_DO;
            _stateAt = now;
            LogDaily("Bắt đầu: " + QuestSummary);
        }

        private void OnQuestComplete(long now)
        {
            if (_complete && _state == S_NPC && _goal == G_CLAIM) return;
            _complete = true;
            LeaveQuest();
            StartTalk(G_CLAIM, now);
        }

        private void MarkDayDone(long now)
        {
            DoneDay = DateTime.Now.ToString("yyyy-MM-dd");
            LeaveQuest();
            _state = S_DAYDONE;
            _stateAt = now;
            QuestType = DailyMobDb.T_NONE;
            QuestSummary = "";
            MapRouter.Instance.Cancel();
            CloseMenuSafe();
            DropFlagIfUsed();
            string endMode = string.IsNullOrEmpty(Profile.DailyOnDayDone) ? "stand_still" : Profile.DailyOnDayDone;
            LogDaily("Hết nhiệm vụ hôm nay (xong " + DoneCount + ", hủy " + CancelCount + ") -> " + endMode);
            _bridge.SendEvent("daily_day_done", DoneDay + "|" + DoneCount + "|" + CancelCount + "|" + endMode);
        }

        private void CancelQuest(long now, string why)
        {
            LogDaily("Hủy NV (" + why + ")");
            LeaveQuest();
            MapRouter.Instance.Cancel();
            StartTalk(G_CANCEL, now);
            CountCancelBurst(now);
        }

        private void CountCancelBurst(long now)
        {
            if (now - _cancelBurstAt > 15000L) { _cancelBurstAt = now; _cancelBurst = 0; }
            if (++_cancelBurst >= 4)
            {
                _cancelBurst = 0;
                _cancelBurstAt = now;
                _backoffUntil = now + 30000L;
                CloseMenuSafe();
                LogDaily("Hủy liên tục 4 lần/15s -> nghỉ 30s");
            }
        }

        private void LeaveQuest()
        {
            _fallbackSelf = _zoneGiveUp = _waitingMobZoneSwitch = _wantThiefZones = _refillGoing = false;
            _spotMap = _spotZone = _lastMoveMap = _lastMoveZone = -1;
            _helperWaitAt = _helperSpotWaitAt = _spotArrive = _zoneTries = 0;
            _lastProgressText = "";
            _goldTryAt.Clear();
            _goldBlockAt.Clear();
            _goldTryCount.Clear();
        }

        private bool IsQuestTypeEnabled(int t) => t switch
        {
            DailyMobDb.T_MOB => Profile.DailyDoMob,
            DailyMobDb.T_GOLD => Profile.DailyDoGold,
            DailyMobDb.T_KILL => Profile.DailyDoKill,
            DailyMobDb.T_THIEF => Profile.DailyDoThief,
            _ => false
        };

        private void SetNote(string fsm, string note)
        {
            FsmLabel = fsm;
            StatusNote = note;
            ModHost.HudStatus = note;
        }

        private void LogDaily(string msg)
        {
            if (string.IsNullOrEmpty(msg) || msg == _lastLogLine) return;
            _lastLogLine = msg;
            _bridge.SendEvent("daily_log", msg);
        }

        private static string OneLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = s.Replace('\n', ' ').Replace('\r', ' ').Trim();
            return t.Length > 220 ? t.Substring(0, 220) + "..." : t;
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

        private void CloseQuestPopupIfNeeded(long now)
        {
            if (ChatPopup.serverChatPopUp == null) return;
            try
            {
                if (ChatPopup.serverChatPopUp.says != null)
                {
                    var sb = new StringBuilder();
                    for (int i = 0; i < ChatPopup.serverChatPopUp.says.Length; i++) sb.Append(ChatPopup.serverChatPopUp.says[i]);
                    string fo = DailyMobDb.FoldVietnamese(sb.ToString());
                    if (fo.Contains("nhiemvu", StringComparison.Ordinal) || fo.Contains("bomong", StringComparison.Ordinal))
                        ChatPopup.serverChatPopUp.perform(1001, null);
                }
            }
            catch { }
        }
    }
}
