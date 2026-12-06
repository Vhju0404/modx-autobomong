using System;
using Mod.Core;
using ModKit;

namespace Mod.Daily
{
    /// <summary>
    /// Plugin chính gắn Auto Nhiệm Vụ Bò Mộng vào ModHost v250.
    /// </summary>
    public sealed class DailyPlugin : ModPluginBase
    {
        private readonly DailyBridge _bridge;
        private readonly DailyEngine _engine;
        private Win32Host _host;
        private int _capSeq;

        public override string Name => "AutoBoMong";

        public DailyPlugin()
        {
            _bridge = new DailyBridge();
            _engine = new DailyEngine(_bridge);
        }

        public override void OnInit(Win32Host host)
        {
            _host = host;
            string pf = ModConfig.GetExtra("profileFile");
            if (!string.IsNullOrEmpty(pf))
                _engine.Profile = DailyProfile.FromFile(pf);
            _engine.Role = ModConfig.GetExtraInt("dailyRole", 0);
            _engine.DoneDay = ModConfig.GetExtra("dailyDoneDate") ?? "";
            ModIpc.LogMirror = msg =>
            {
                if (msg != null && (msg.StartsWith("NAV_", StringComparison.Ordinal) || msg.StartsWith("CAPSULE_", StringComparison.Ordinal)))
                    _bridge.SendEvent("daily_log", msg);
            };
            _bridge.Start();
        }

        public override void OnTick(int frameTick, long nowMs)
        {
            _bridge.PumpCommands(_engine, _host);
            _engine.Tick(nowMs);
            _bridge.MaybeSendTelemetry(_engine, nowMs);
        }

        public override void OnDialog(string text)
        {
            _engine.EnqueueServerText(text);
            string f = DailyMobDb.FoldVietnamese(text ?? "");
            bool isTempLock = f.Contains("tamkhoa", StringComparison.Ordinal);
            if (!isTempLock && (f.Contains("saitaikhoan", StringComparison.Ordinal) || f.Contains("saimatkhau", StringComparison.Ordinal) ||
                f.Contains("bikhoa", StringComparison.Ordinal) || f.Contains("khongtontai", StringComparison.Ordinal)))
            {
                _bridge.SendEvent("fatal_error", text);
                return;
            }
            if (!GameOps.IsInWorldSession && !string.IsNullOrWhiteSpace(text))
            {
                string one = text.Replace('\n', ' ').Replace('\r', ' ').Trim();
                if (one.Length > 140) one = one.Substring(0, 140);
                _bridge.SendEvent("login_status", one);
            }
        }

        public override void OnServerInfo(string text) => _engine.EnqueueServerText(text);
        public override void OnChatPopup(string text) => _engine.EnqueueServerText(text);
        public override void OnProgressText(sbyte id, string text, short timeSec) => _engine.OnProgressText(id, text, timeSec);
        public override void OnZoneListReceived() => _engine.OnZoneListReceived();
        public override void OnDisconnected(bool isMainSession)
        {
            if (isMainSession) _engine.OnDisconnected();
        }

        public override void OnCaptchaImage(byte[] pngBytes, string challenge)
        {
            string reqId = "cap_" + (++_capSeq) + "_" + Environment.TickCount64;
            _bridge.SendCaptcha(reqId, pngBytes, challenge ?? "");
        }

        public override void OnShutdown()
        {
            ModIpc.LogMirror = null;
            _bridge.Stop();
        }
    }
}
