using System;
using ModKit;

namespace Mod.Core
{
    public enum SessionPhase
    {
        Standby = 0,
        Booting = 1,
        Authenticating = 2,
        InGame = 3,
        Cooldown = 4,
        Backoff = 5,
        Maintenance = 6,
        Fatal = 7,
        CreateChar = 8
    }

    public enum NoticeKind
    {
        None = 0,
        FatalAuth = 1,
        Maintenance = 2,
        CooldownWait = 3
    }

    public enum MaintenanceNoticeKind
    {
        None = 0,
        AdvanceWarning = 1,
        Imminent = 2,
        Active = 3
    }

    /// <summary>
    /// Máy trạng thái vòng đời phiên kết nối viết mới hoàn toàn cho tool chạy đa tab 24/7.
    /// Đã xác minh thân hàm callee: đồng bộ credential vào RAM Rms trước LoginScr.doLogin(),
    /// chống null ServerListScreen.address và nhận diện màn CreateCharScr.
    /// </summary>
    public sealed class SessionGuard : ModPluginBase
    {
        public static readonly SessionGuard Instance = new SessionGuard();
        private const string LeaseName = "core.session";

        private SessionPhase phase = SessionPhase.Standby;
        private long nextActionAtMs;
        private long enteredPhaseAtMs;
        private int consecutiveFailures;
        private string lastReason = "";
        private bool createCharNotified;
        private long resHandshakeAtMs;
        private long resDownloadStartedAtMs;
        private int resLastPercent = -1;
        private long resLastProgressAtMs;

        public override string Name => "Core.SessionGuard";
        public SessionPhase Phase => phase;
        public string LastReason => lastReason;
        public long NextActionAtMs => nextActionAtMs;
        public int ConsecutiveFailures => consecutiveFailures;

        public bool IsAutomated => ModConfig.ManagedMode && !string.IsNullOrEmpty(ModConfig.Username);

        public void ResetForTest()
        {
            phase = SessionPhase.Standby;
            nextActionAtMs = 0;
            enteredPhaseAtMs = 0;
            consecutiveFailures = 0;
            lastReason = "";
            createCharNotified = false;
            resHandshakeAtMs = 0;
            resDownloadStartedAtMs = 0;
            resLastPercent = -1;
            resLastProgressAtMs = 0;
        }

        /// <summary>
        /// LoginScr.doLogin() đọc trực tiếp Rms.RMS_acc và Rms.RMS_pass thay vì tfUser/tfPass.
        /// Trong ManagedMode, Rms lưu thuần trong RAM (MemRms) nên không ghi đĩa, không đụng tab khác.
        /// </summary>
        public static bool SyncCredentialsToRms()
        {
            if (string.IsNullOrEmpty(ModConfig.Username) || string.IsNullOrEmpty(ModConfig.Password))
                return false;
            Rms.saveRMSString(Rms.RMS_acc, ModConfig.Username);
            Rms.saveRMSString(Rms.RMS_pass, ModConfig.Password);
            return true;
        }

        public override void OnInit(Win32Host host)
        {
            ModHost.RelogHandler = () => ForceRelog("manual");
            if (IsAutomated)
            {
                ModConfig.OverrideLoginTimer = true;
                ServerListScreen.isAutoLogin = false;
                SyncCredentialsToRms();
                Transition(SessionPhase.Booting, Environment.TickCount64, 0, "init");
            }
        }

        /// <summary>
        /// Phân loại màn hình ngoài GameScr để SessionGuard không đá nhau với form 18+ (RegisterScreen),
        /// màn tạo nhân vật (CreateCharScr), màn tàu vũ trụ (TransportScr) hoặc ô nhập liệu NPC (ClientInput).
        /// </summary>
        public static bool IsInWorldScreenState(bool isGameScr, bool isClientInput, bool hasLoadedChar, bool isLoadingMap, bool isConnected, bool isTransportScr = false)
            => (isGameScr || isClientInput || isTransportScr) && hasLoadedChar && !isLoadingMap && isConnected;

        public static bool IsInWorldScreen(mScreen currentScreen, bool hasLoadedChar, bool isLoadingMap, bool isConnected)
        {
            if (currentScreen == null) return false;
            return IsInWorldScreenState(
                currentScreen == GameScr.instance,
                currentScreen is Assets.src.g.ClientInput,
                hasLoadedChar, isLoadingMap, isConnected,
                currentScreen is TransportScr);
        }

        public static bool IsYieldLoginScreenType(Type screenType)
            => screenType == typeof(CreateCharScr) || screenType == typeof(Assets.src.g.RegisterScreen);

        public static bool IsYieldLoginScreen(mScreen currentScreen)
            => currentScreen is CreateCharScr || currentScreen is Assets.src.g.RegisterScreen;

        public override void OnTick(int frameTick, long nowMs)
        {
            if (!IsAutomated || ModConfig.Paused) return;
            if (phase == SessionPhase.Fatal) return;

            Char me = Char.myCharz();
            bool hasChar = me != null && !string.IsNullOrEmpty(me.cName);
            bool currentlyInGame = GameOps.InGame
                || IsInWorldScreen(GameCanvas.currentScreen, hasChar, Char.isLoadingMap, Session_ME.gI().isConnected());
            if (currentlyInGame)
            {
                createCharNotified = false;
                if (phase != SessionPhase.InGame)
                {
                    consecutiveFailures = 0;
                    ControlLease.Release(LeaseName);
                    Transition(SessionPhase.InGame, nowMs, 0, "entered-world");
                    ModHost.HudStatus = "InGame";
                    ModIpc.EmitSignal("IN_GAME", $"{me?.cName ?? ""}@map{TileMap.mapID}");
                }
                return;
            }

            if (IsYieldLoginScreen(GameCanvas.currentScreen))
            {
                ControlLease.Release(LeaseName);
                bool isCreate = GameCanvas.currentScreen is CreateCharScr;
                if (phase != SessionPhase.CreateChar)
                {
                    Transition(SessionPhase.CreateChar, nowMs, 0, isCreate ? "create-char-screen" : "register-kyc-screen");
                    ModHost.HudStatus = isCreate ? "CreateChar" : "RegisterKYC";
                }
                if (isCreate && !createCharNotified)
                {
                    createCharNotified = true;
                    ModIpc.EmitSignal("NEED_CREATE_CHAR", ModConfig.Username);
                }
                return;
            }
            createCharNotified = false;

            if (phase == SessionPhase.InGame && !currentlyInGame)
            {
                ScheduleBackoff(nowMs, "left-world");
                return;
            }

            if (LoginScr.timeLogin > 0)
            {
                int waitSec = System.Math.Clamp((int)LoginScr.timeLogin + 1, 2, 180);
                LoginScr.timeLogin = 0;
                Transition(SessionPhase.Cooldown, nowMs, waitSec * 1000, $"server-login-wait-{waitSec}s");
                ModHost.HudStatus = $"Cooldown {waitSec}s";
                return;
            }

            if (nowMs < nextActionAtMs)
            {
                long remainSec = System.Math.Max(1, (nextActionAtMs - nowMs + 999) / 1000);
                ModHost.HudStatus = $"{phase} ({remainSec}s)";
                return;
            }

            if (phase == SessionPhase.Cooldown || phase == SessionPhase.Backoff
                || phase == SessionPhase.Maintenance || phase == SessionPhase.CreateChar)
            {
                Transition(SessionPhase.Booting, nowMs, 0, "retry-ready");
            }

            if (!ControlLease.TryAcquire(LeaseName, LeaseTier.Critical, 4000, nowMs))
                return;

            DriveLoginStep(nowMs);
        }

        public override void OnDialog(string text)
        {
            if (!IsAutomated) return;
            HandleNotice(text, Environment.TickCount64);
        }

        public override void OnServerInfo(string text)
        {
            if (!IsAutomated) return;
            NoticeKind kind = ClassifyNotice(text);
            if (kind == NoticeKind.Maintenance)
                HandleNotice(text, Environment.TickCount64);
        }

        public override void OnDisconnected(bool isMainSession)
        {
            if (!isMainSession || !IsAutomated) return;
            resHandshakeAtMs = 0;
            resDownloadStartedAtMs = 0;
            resLastPercent = -1;
            resLastProgressAtMs = 0;
            ModIpc.EmitSignal("DISCONNECTED", phase.ToString());
            if (phase != SessionPhase.Fatal && phase != SessionPhase.Maintenance)
                ScheduleBackoff(Environment.TickCount64, "socket-lost");
        }

        public void ForceRelog(string reason = "relog")
        {
            long now = Environment.TickCount64;
            try { Session_ME.gI().close(); } catch { }
            try { Session_ME2.gI().close(); } catch { }
            if (IsAutomated)
                Transition(SessionPhase.Cooldown, now, 3000, reason);
        }

        public static NoticeKind ClassifyNotice(string raw)
        {
            string f = ModConfig.Fold(raw);
            if (f.Length == 0) return NoticeKind.None;

            if (f.Contains("tamkhoa"))
                return NoticeKind.CooldownWait;

            if (f.Contains("saitaikhoan") || f.Contains("saimatkhau") || f.Contains("khongchinhxac")
                || f.Contains("khongdung") || f.Contains("khongtontai")
                || f.Contains("bikhoa") || f.Contains("vinhvien") || f.Contains("taikhoanbikhoa"))
                return NoticeKind.FatalAuth;

            MaintenanceNoticeKind maint = ClassifyMaintenanceNotice(raw);
            if (maint == MaintenanceNoticeKind.Active || maint == MaintenanceNoticeKind.Imminent)
                return NoticeKind.Maintenance;

            if (f.Contains("dangonline") || f.Contains("vuilongdoi") || f.Contains("vuilongcho")
                || f.Contains("xincho") || f.Contains("ketnoilai") || f.Contains("dangdangnhap")
                || f.Contains("quanhieu") || f.Contains("thulai")
                || (f.Contains("giay") && (f.Contains("cho") || f.Contains("doi") || f.Contains("sau"))))
                return NoticeKind.CooldownWait;

            return NoticeKind.None;
        }

        public static MaintenanceNoticeKind ClassifyMaintenanceNotice(string raw)
        {
            string f = ModConfig.Fold(raw);
            if (f.Length == 0) return MaintenanceNoticeKind.None;
            if (!f.Contains("baotri") && !f.Contains("dangcapnhat") && !f.Contains("serverdangdong")
                && !f.Contains("maychudangbaotri"))
                return MaintenanceNoticeKind.None;

            if (f.Contains("dangbaotri") || f.Contains("maychudangbaotri")
                || f.Contains("dangcapnhat") || f.Contains("serverdangdong"))
                return MaintenanceNoticeKind.Active;

            bool isCountdown = f.Contains("sebaotri") || f.Contains("sapbaotri") || f.Contains("sau") || f.Contains("con");
            if (isCountdown)
            {
                if (f.Contains("gio") || f.Contains("tieng")) return MaintenanceNoticeKind.AdvanceWarning;
                if (f.Contains("phut"))
                {
                    int mins = ExtractFirstNumber(raw);
                    return mins > 1 ? MaintenanceNoticeKind.AdvanceWarning : MaintenanceNoticeKind.Imminent;
                }
                if (f.Contains("giay")) return MaintenanceNoticeKind.Imminent;
            }
            return MaintenanceNoticeKind.Active;
        }

        private static int ExtractFirstNumber(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return -1;
            int val = 0;
            bool found = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c >= '0' && c <= '9') { found = true; val = val * 10 + (c - '0'); if (val > 9999) break; }
                else if (found) break;
            }
            return found ? val : -1;
        }

        public static int ParseWaitSeconds(string raw, int defaultSec = 32)
        {
            string f = ModConfig.Fold(raw);
            int n = ExtractFirstNumber(raw);
            if (n > 0)
            {
                if (f.Contains("gio") || f.Contains("tieng"))
                    return System.Math.Clamp(n * 3600 + 30, 60, 7200);
                if (f.Contains("phut"))
                    return System.Math.Clamp(n * 60 + 15, 60, 3600);
                return System.Math.Clamp(n + 3, 10, 180);
            }
            return System.Math.Clamp(defaultSec, 15, 180);
        }

        public static int ComputeBackoffMs(int attempt, int seed = 0)
        {
            int capped = System.Math.Clamp(attempt, 1, 6);
            int baseMs = 2000 << (capped - 1); // 2s, 4s, 8s, 16s, 32s, 64s
            int jitter = System.Math.Abs((seed * 7919 + capped * 313) % 1500);
            return System.Math.Min(65000, baseMs + jitter);
        }

        public void HandleNotice(string raw, long nowMs)
        {
            NoticeKind kind = ClassifyNotice(raw);
            if (kind == NoticeKind.None) return;

            if (kind == NoticeKind.FatalAuth)
            {
                Transition(SessionPhase.Fatal, nowMs, 0, raw);
                ControlLease.Release(LeaseName);
                ModHost.HudStatus = "FATAL: Auth";
                ModIpc.EmitSignal("FATAL_ERROR", raw);
                return;
            }
            if (kind == NoticeKind.Maintenance)
            {
                Transition(SessionPhase.Maintenance, nowMs, 60000, raw);
                ModHost.HudStatus = "Maintenance 60s";
                ModIpc.EmitSignal("MAINTENANCE", raw);
                return;
            }
            if (kind == NoticeKind.CooldownWait)
            {
                int waitSec = ParseWaitSeconds(raw, ModConfig.RelogCooldownSec > 0 ? ModConfig.RelogCooldownSec : 32);
                Transition(SessionPhase.Cooldown, nowMs, waitSec * 1000, raw);
                ModHost.HudStatus = $"Chờ server {waitSec}s";
            }
        }

        public void ScheduleBackoff(long nowMs, string reason, int seed = -1)
        {
            if (!ModConfig.AutoRelog)
            {
                Transition(SessionPhase.Standby, nowMs, 0, reason);
                ControlLease.Release(LeaseName);
                return;
            }
            consecutiveFailures++;
            int actualSeed = seed >= 0 ? seed : Environment.ProcessId;
            int delay = ComputeBackoffMs(consecutiveFailures, actualSeed);
            Transition(SessionPhase.Backoff, nowMs, delay, reason);
        }

        /// <summary>
        /// Quyết định tại màn hình ServerListScreen khi đang ở chế độ hiện cửa sổ:
        /// trả về 0 = sẵn sàng sang LoginScr, 1 = chờ máy chủ/đang tải dữ liệu, 2 = kích hoạt tải dữ liệu (perform(2)).
        /// </summary>
        public static int EvaluateResourceGate(
            bool presentationActive, bool loadScreen, bool hasCachedResVersion,
            bool isGetData, bool hasCmdDownload, long sinceHandshakeMs, long sinceProgressMs)
        {
            if (!presentationActive) return 0;
            if (loadScreen && hasCachedResVersion && !isGetData) return 0;
            if (isGetData)
                return sinceProgressMs < 25000L ? 1 : 0;
            if (hasCmdDownload) return 2;
            if (!hasCachedResVersion && sinceHandshakeMs < 3500L) return 1;
            if (!loadScreen && sinceHandshakeMs < 3500L) return 1;
            return !hasCachedResVersion ? 2 : 0;
        }

        private void DriveLoginStep(long nowMs)
        {
            if (GameCanvas.currentDialog != null)
                GameCanvas.endDlg();

            if (GameCanvas.currentScreen is SplashScr)
            {
                ModHost.HudStatus = "Splash...";
                return;
            }

            if ((GameCanvas.currentScreen == GameScr.instance || GameCanvas.currentScreen is Assets.src.g.ClientInput)
                && !Session_ME.gI().isConnected())
            {
                if (ActionGate.TryPass(ActionChannel.Login, nowMs))
                {
                    ModHost.HudStatus = "Mất kết nối -> đăng nhập lại...";
                    if (GameCanvas.serverScreen == null) GameCanvas.serverScreen = new ServerListScreen();
                    GameCanvas.instance?.doResetToLoginScr(GameCanvas.serverScreen);
                }
                return;
            }

            if (GameCanvas.currentScreen is ServerListScreen)
            {
                ModHost.ApplyTargetServer();
                if (!Session_ME.gI().isConnected())
                {
                    resHandshakeAtMs = 0;
                    resDownloadStartedAtMs = 0;
                    resLastPercent = -1;
                    resLastProgressAtMs = 0;
                    if (ActionGate.TryPass(ActionChannel.Login, nowMs))
                        ConnectTargetServerSafe();
                    return;
                }
                if (!Session_ME.HandshakeComplete || Controller.isConnectOK)
                    return;

                if (resHandshakeAtMs == 0) resHandshakeAtMs = nowMs;
                bool hasRes = !string.IsNullOrEmpty(Rms.loadRMSString(Rms.ResVersionKey));
                if (ServerListScreen.isGetData)
                {
                    if (resDownloadStartedAtMs == 0)
                    {
                        resDownloadStartedAtMs = nowMs;
                        resLastProgressAtMs = nowMs;
                        resLastPercent = ServerListScreen.percent;
                    }
                    else if (ServerListScreen.percent != resLastPercent)
                    {
                        resLastPercent = ServerListScreen.percent;
                        resLastProgressAtMs = nowMs;
                    }
                }
                else
                {
                    resDownloadStartedAtMs = 0;
                    resLastPercent = -1;
                    resLastProgressAtMs = nowMs;
                }

                long sinceHandshake = nowMs - resHandshakeAtMs;
                long sinceProgress = resDownloadStartedAtMs > 0 ? (nowMs - resLastProgressAtMs) : 0;
                int gate = EvaluateResourceGate(
                    PresentationState.Active, ServerListScreen.loadScreen, hasRes,
                    ServerListScreen.isGetData, ServerListScreen.cmdDownload != null,
                    sinceHandshake, sinceProgress);

                if (gate == 2)
                {
                    if (ActionGate.TryPass(ActionChannel.Login, nowMs))
                    {
                        resDownloadStartedAtMs = nowMs;
                        resLastProgressAtMs = nowMs;
                        resLastPercent = ServerListScreen.percent;
                        ModHost.HudStatus = "Bắt đầu tải tài nguyên...";
                        GameCanvas.serverScreen?.perform(2, null);
                    }
                    return;
                }
                if (gate == 1)
                {
                    ModHost.HudStatus = ServerListScreen.isGetData
                        ? $"Đang tải dữ liệu ({ServerListScreen.percent}%)..."
                        : "Kiểm tra tài nguyên...";
                    return;
                }

                if (ActionGate.TryPass(ActionChannel.Login, nowMs))
                {
                    if (GameCanvas.loginScr == null) GameCanvas.loginScr = new LoginScr();
                    GameCanvas.loginScr.switchToMe();
                }
                return;
            }

            if (GameCanvas.currentScreen is LoginScr login)
            {
                if (phase == SessionPhase.Authenticating)
                {
                    if (nowMs - enteredPhaseAtMs < 15000)
                        return;
                    try { Session_ME.gI().close(); } catch { }
                    ScheduleBackoff(nowMs, "auth-timeout");
                    ModHost.HudStatus = "Đăng nhập quá hạn -> thử lại...";
                    return;
                }

                if (!ActionGate.TryPass(ActionChannel.Login, nowMs))
                    return;

                if (!SyncCredentialsToRms())
                {
                    Transition(SessionPhase.Fatal, nowMs, 0, "missing-credentials");
                    ControlLease.Release(LeaseName);
                    ModHost.HudStatus = "FATAL: Missing Pass";
                    ModIpc.EmitSignal("FATAL_ERROR", "missing-credentials");
                    return;
                }

                ModHost.ApplyTargetServer();
                if (!Session_ME.gI().isConnected())
                {
                    ConnectTargetServerSafe();
                    ModHost.HudStatus = "Connecting...";
                    return;
                }
                if (!Session_ME.HandshakeComplete || Controller.isConnectOK)
                    return;

                login.tfUser?.setText(ModConfig.Username);
                login.tfPass?.setText(ModConfig.Password ?? "");
                Transition(SessionPhase.Authenticating, nowMs, 0, "doLogin");
                ModHost.HudStatus = "Authenticating...";
                login.doLogin();
            }
        }

        private static void ConnectTargetServerSafe()
        {
            int idx = ServerListScreen.ipSelect;
            if (ServerListScreen.address != null && ServerListScreen.port != null
                && idx >= 0 && idx < ServerListScreen.address.Length && idx < ServerListScreen.port.Length)
            {
                ServerListScreen.ConnectIP();
                return;
            }
            if (GameConfig.Language != mResources.language)
                mResources.loadLanguague((sbyte)GameConfig.Language);
            GameCanvas.connect();
        }

        private void Transition(SessionPhase next, long nowMs, int delayMs, string reason)
        {
            phase = next;
            enteredPhaseAtMs = nowMs;
            nextActionAtMs = delayMs > 0 ? nowMs + delayMs : nowMs;
            lastReason = reason ?? "";
        }
    }
}
