using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using Mod.Core;
using ModKit;

namespace Mod.Daily
{
    /// <summary>
    /// Cầu nối TCP NDJSON 1-1 giữa .NET 10 NroClient250 và Go QLTK Hub (127.0.0.1:20288).
    /// Dùng Utf8JsonWriter (0 cảnh báo IL2026 khi PublishTrimmed=true).
    /// </summary>
    public sealed class DailyBridge
    {
        private const string BrandTitle = "MOD X";
        private const string BrandTeam = "H TEAM";
        private const string BrandKey = "HX9#2026!HTEAM@MODX";

        private readonly object _writeLock = new object();
        private readonly ConcurrentQueue<string> _incoming = new ConcurrentQueue<string>();

        private volatile bool _running;
        private volatile bool _connected;
        private TcpClient _client;
        private StreamWriter _writer;
        private Thread _worker;
        private long _lastTelemMs;
        private long _lastLoginHbMs;
        private string _lastSig = "";

        public bool IsConnected => _connected;

        public static string ComputeSessionSig(string accountId)
        {
            string s = BrandTitle + ":" + BrandTeam + ":" + BrandKey + ":C:" + (accountId ?? "").Trim();
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < s.Length; i++)
            {
                h ^= (byte)s[i];
                h *= 1099511628211UL;
            }
            return h.ToString("x16");
        }

        public void Start()
        {
            if (_running || ModConfig.IpcPort <= 0) return;
            _running = true;
            _worker = new Thread(NetLoop) { IsBackground = true, Name = "DailyBridge" };
            _worker.Start();
        }

        public void Stop()
        {
            _running = false;
            CloseConn();
        }

        private void CloseConn()
        {
            _connected = false;
            lock (_writeLock)
            {
                try { _writer?.Dispose(); } catch { }
                _writer = null;
                try { _client?.Close(); } catch { }
                _client = null;
            }
        }

        private void NetLoop()
        {
            while (_running)
            {
                try
                {
                    var cli = new TcpClient { NoDelay = true };
                    cli.Connect("127.0.0.1", ModConfig.IpcPort);
                    var ns = cli.GetStream();
                    var w = new StreamWriter(ns, new UTF8Encoding(false)) { AutoFlush = true };
                    var r = new StreamReader(ns, Encoding.UTF8);

                    lock (_writeLock)
                    {
                        _client = cli;
                        _writer = w;
                        _connected = true;
                    }

                    SendHello();

                    while (_running && cli.Connected)
                    {
                        string line = r.ReadLine();
                        if (line == null) break;
                        if (line.Length > 0) _incoming.Enqueue(line);
                    }
                }
                catch { }
                finally
                {
                    CloseConn();
                }

                for (int i = 0; i < 20 && _running; i++)
                    Thread.Sleep(100);
            }
        }

        private void SendLine(string json)
        {
            if (!_connected || string.IsNullOrEmpty(json)) return;
            lock (_writeLock)
            {
                if (!_connected || _writer == null) return;
                try { _writer.WriteLine(json); }
                catch { _connected = false; }
            }
        }

        private void SendHello()
        {
            string accId = ModConfig.AccountId ?? "";
            string user = ModConfig.Username ?? "";
            int pid = Process.GetCurrentProcess().Id;
            string sig = ComputeSessionSig(accId);

            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "hello");
                w.WriteString("account_id", accId);
                w.WriteString("username", user);
                w.WriteNumber("pid", pid);
                w.WriteString("sig", sig);
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void SendEvent(string kind, string message)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "event");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteString("kind", kind ?? "log");
                w.WriteString("message", message ?? "");
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void SendCaptcha(string requestId, byte[] pngBytes, string hint)
        {
            if (pngBytes == null || pngBytes.Length == 0) return;
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "captcha");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteString("request_id", requestId ?? "");
                w.WriteString("image_b64", Convert.ToBase64String(pngBytes));
                w.WriteString("hint", hint ?? "");
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void PumpCommands(DailyEngine engine, Win32Host host)
        {
            while (_incoming.TryDequeue(out string line))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("cmd", out var cmdEl) || cmdEl.ValueKind != JsonValueKind.String)
                        continue;
                    string cmd = cmdEl.GetString() ?? "";
                    JsonElement data = root.TryGetProperty("data", out var d) ? d : default;
                    HandleCommand(cmd, data, engine, host);
                }
                catch { }
            }
        }

        private void HandleCommand(string cmd, JsonElement data, DailyEngine engine, Win32Host host)
        {
            switch (cmd)
            {
                case "profile_update":
                    engine.ApplyProfileJson(data);
                    break;
                case "daily_account_sync":
                    if (data.ValueKind == JsonValueKind.Object)
                    {
                        int role = data.TryGetProperty("daily_role", out var rEl) && rEl.TryGetInt32(out int rv) ? rv : engine.Role;
                        string doneDay = data.TryGetProperty("daily_done_date", out var dEl) && dEl.ValueKind == JsonValueKind.String ? (dEl.GetString() ?? "") : "";
                        int doneCnt = data.TryGetProperty("daily_done_count", out var dcEl) && dcEl.TryGetInt32(out int dcv) ? dcv : -1;
                        int cancelCnt = data.TryGetProperty("daily_cancel_count", out var ccEl) && ccEl.TryGetInt32(out int ccv) ? ccv : -1;
                        engine.SyncAccountConfig(role, doneDay, doneCnt, cancelCnt);
                    }
                    break;
                case "daily_dispatch":
                    if (data.ValueKind == JsonValueKind.Object)
                    {
                        string peer = data.TryGetProperty("peer", out var pEl) && pEl.ValueKind == JsonValueKind.String ? (pEl.GetString() ?? "") : "";
                        string clients = data.TryGetProperty("clients", out var cEl) && cEl.ValueKind == JsonValueKind.String ? (cEl.GetString() ?? "") : "";
                        engine.SetDispatch(peer, clients);
                    }
                    break;
                case "pause":
                    ModHost.SetPaused(true);
                    break;
                case "resume":
                    ModHost.SetPaused(false);
                    break;
                case "switch_zone":
                    if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("zone_id", out var zEl) && zEl.TryGetInt32(out int z))
                        Service.gI().requestChangeZone(z, -1);
                    else
                        engine.RequestQuietZoneSwitch();
                    break;
                case "toggle_black_screen":
                    EcoRender.Apply(EcoRender.Mode == EcoMode.Blackout ? EcoMode.Full : EcoMode.Blackout);
                    break;
                case "toggle_mob_graphics":
                    engine.Profile.ShowMobGraphics = !engine.Profile.ShowMobGraphics;
                    break;
                case "toggle_char_graphics":
                    engine.Profile.ShowCharGraphics = !engine.Profile.ShowCharGraphics;
                    break;
                case "toggle_fast_attack":
                    engine.Profile.FastAttackNoAnim = !engine.Profile.FastAttackNoAnim;
                    break;
                case "set_privacy":
                    if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("enabled", out var eEl))
                        EcoRender.MaskCredentials = eEl.ValueKind == JsonValueKind.True;
                    break;
                case "captcha_answer":
                    if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("answer", out var aEl) && aEl.ValueKind == JsonValueKind.String)
                        ModHost.SubmitCaptchaAnswer(aEl.GetString() ?? "");
                    break;
                case "trim_memory":
                    try { GC.Collect(); } catch { }
                    break;
                case "resize":
                    if (data.ValueKind == JsonValueKind.Object)
                    {
                        int rw = data.TryGetProperty("width", out var wEl) && wEl.TryGetInt32(out int wv) ? wv : 0;
                        int rh = data.TryGetProperty("height", out var hEl) && hEl.TryGetInt32(out int hv) ? hv : 0;
                        if (rw > 0 && rh > 0) host?.ResizeWindow(rw, rh, isOuterSize: true);
                    }
                    break;
                case "exit":
                    Environment.Exit(0);
                    break;
            }
        }

        public void MaybeSendTelemetry(DailyEngine engine, long nowMs)
        {
            if (!_connected) return;
            Char me = GameOps.Me;
            if (!GameOps.IsInWorldSession || me == null)
            {
                if (nowMs - _lastLoginHbMs >= 3000)
                {
                    _lastLoginHbMs = nowMs;
                    SendEvent("login_heartbeat", ModHost.HudStatus ?? "Đang kết nối...");
                }
                return;
            }
            if (Char.isLoadingMap) return;

            string fsm = engine.FsmLabel;
            string status = engine.StatusNote;
            int hpm = engine.GetHitsPerMin(nowMs);
            string sig = $"{me.charID}|{TileMap.mapID}|{TileMap.zoneID}|{me.cHP}|{me.xu}|{fsm}|{status}|{engine.DoneCount}|{engine.CancelCount}|{engine.ProgDone}/{engine.ProgNeed}|{engine.NeedRole}|{engine.HelperReady}|{engine.SpotTag}|{engine.TotalHits}";
            if (sig == _lastSig && nowMs - _lastTelemMs < 2500) return;
            if (nowMs - _lastTelemMs < 350 && fsm == "QUEST") return;
            _lastSig = sig;
            _lastTelemMs = nowMs;

            int bagUsed = 0, bagMax = me.arrItemBag?.Length ?? 0;
            if (me.arrItemBag != null)
                for (int i = 0; i < me.arrItemBag.Length; i++)
                    if (me.arrItemBag[i] != null) bagUsed++;
            int boxUsed = 0, boxMax = me.arrItemBox?.Length ?? 0;
            if (me.arrItemBox != null)
                for (int i = 0; i < me.arrItemBox.Length; i++)
                    if (me.arrItemBox[i] != null) boxUsed++;

            int zPl = GameScr.vCharInMap != null ? GameScr.vCharInMap.size() + 1 : 1;

            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "telemetry");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteNumber("char_id", me.charID);
                w.WriteString("char_name", me.cName ?? "");
                w.WriteNumber("gender", me.cgender);
                w.WriteNumber("map_id", TileMap.mapID);
                w.WriteString("map_name", TileMap.mapName ?? ("Map " + TileMap.mapID));
                w.WriteNumber("zone_id", TileMap.zoneID);
                w.WriteNumber("zone_players", zPl);
                w.WriteNumber("zone_max", 15);
                w.WriteNumber("cx", me.cx);
                w.WriteNumber("cy", me.cy);
                w.WriteNumber("hp", me.cHP);
                w.WriteNumber("hp_max", me.cHPFull);
                w.WriteNumber("mp", me.cMP);
                w.WriteNumber("mp_max", me.cMPFull);
                w.WriteNumber("power", me.cPower);
                w.WriteNumber("gold", me.xu);
                w.WriteNumber("gem", me.luong);
                w.WriteNumber("gem_lock", me.luongKhoa);
                w.WriteNumber("bag_used", bagUsed);
                w.WriteNumber("bag_max", bagMax);
                w.WriteNumber("box_used", boxUsed);
                w.WriteNumber("box_max", boxMax);
                w.WriteString("fsm_state", fsm);
                w.WriteString("status_text", status);
                w.WriteNumber("hits_per_min", hpm);
                w.WriteNumber("total_hits", engine.TotalHits);
                w.WriteString("target_mob", engine.TargetMob ?? "");
                w.WriteString("active_skill", engine.ActiveSkill ?? "");
                w.WriteBoolean("paused", ModConfig.Paused);
                w.WriteBoolean("black_screen", EcoRender.Mode == EcoMode.Blackout);
                w.WriteNumber("daily_role", engine.Role);
                w.WriteString("daily_type", engine.QuestTypeKey);
                w.WriteString("daily_quest", engine.QuestSummary);
                w.WriteString("daily_need", engine.NeedRole);
                w.WriteBoolean("daily_ready", engine.HelperReady);
                w.WriteString("daily_spot", engine.SpotTag);
                w.WriteNumber("daily_done_count", engine.DoneCount);
                w.WriteNumber("daily_cancel_count", engine.CancelCount);
                w.WriteString("daily_done_day", engine.DoneDay);
                w.WriteNumber("daily_prog_done", engine.ProgDone < 0 ? 0 : engine.ProgDone);
                w.WriteNumber("daily_prog_need", engine.ProgNeed < 0 ? 0 : engine.ProgNeed);
                w.WriteString("daily_peer", engine.DispatchPeer);
                w.WriteString("daily_clients", engine.DispatchClients);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }
    }
}
