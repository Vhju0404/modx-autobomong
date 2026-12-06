# NRO Client v250 Tool Base (Zero-Unity `.NET 10` + Clean-Room Tool SDK)

Client nền NRO v250 thuần `.NET 10` Win32/GDI+ (không Unity, không rác mod ngoài), kèm bộ lõi tool viết mới hoàn toàn (clean-room) dành cho chạy đa tab 24/7 dưới QLTK.

## Kiến trúc 3 tầng

- `src/Engine/`, `src/App/`, `src/Game/`, `src/Storage/`, `assets/` — lõi Win32/GDI+ v250 sạch (chỉ nối 16 điểm hook ranh giới sang `ModKit`).
- `src/ModKit/` — hạ tầng đa tab tổng quát:
  - `IModPlugin.cs` — 17 hook chuẩn (`OnInit`, `OnTick`, `OnDrawHud`, `OnChatCommand`, `OnDialog`, `OnServerInfo`, `OnCharChat`, `OnChatPopup`, `OnClientInput`, `OnCaptchaImage`, `OnCaptchaExploded`, `OnDisconnected`, `OnMapLoaded`, `OnZoneListReceived`, `OnPauseChanged`, `OnIpcCommand`, `OnShutdown`).
  - `FrameQueue.cs` — hàng đợi `ConcurrentQueue<Action>` không lock, xả theo ngân sách mỗi tick.
  - `ActionGate.cs` — điều tiết tần suất gói gửi `Service.gI()` theo 7 kênh (`Move`, `Combat`, `Npc`, `Zone`, `Item`, `Chat`, `Login`) tránh spam gây disconnect.
  - `ControlLease.cs` — trọng tài cấp quyền theo mức ưu tiên số (`Critical=0`, `Survival=20`, `Navigation=50`, `Task=80`, `Idle=100`) + TTL + callback nhường quyền.
  - `EcoRender.cs` — chính sách hiển thị 4 mức tập trung (`Full`, `Lite`, `Grid`, `Blackout`) + tắt âm thanh + che tài khoản (`--mask-cred`).
  - `ModConfig.cs` — 21 server chính thức, `--stdin-launch` JSON không lộ mật khẩu trên CLI, `Extra` key-value cho từng tool, `Fold()` bỏ dấu tiếng Việt dưới `InvariantGlobalization=true`.
  - `ModProxy.cs` — HTTP CONNECT (Basic Auth) + SOCKS5 (RFC 1928/1929), `NoDelay=true`, **fail-closed** tuyệt đối.
  - `ModIpc.cs` — NDJSON TCP `127.0.0.1` hai chiều có cận trên dòng (`16KB`), `serverIndex`, `cmd_ack`, cầu `captcha`↔`captcha_answer` (`show`, `hide`, `resize`, `stop`, `pause`, `resume`, `eco`, `relog`, `cmd`, `config`, `captcha_answer` <-> `hello`, `state`, `log`, `event`, `cmd_ack`, `captcha`).
  - `ModHost.cs` — điểm nối duy nhất, HUD nền và lệnh nhanh `/hud`, `/lowgfx`, `/speed`, `/fps`, `/eco <full|lite|grid|blackout>`, `/pause`, `/lease`, `/relog`, `/pos`.
- `src/Mod/Core/` — bộ lõi tool viết mới dùng chung (đăng ký sẵn trong `src/Mod/ModRegistry.cs`):
  - `SessionGuard.cs` — FSM vòng đời phiên (`Booting -> Authenticating -> InGame / CreateChar / Cooldown / Backoff / Maintenance / Fatal`), đồng bộ RAM `Rms` cho `LoginScr.doLogin()`, chống null `ConnectIP()`.
  - `SurvivalGuard.cs` — sinh tồn tầng `LeaseTier.Survival` (tắt mặc định; bật bằng `autoBean`, `beanHp`, `beanMp`, `autoRevive`, `autoPick` hoặc `/surv`).
  - `MapGraph.cs` + `MapRouter.cs` — đồ thị đầy đủ map NRO thật (Trái Đất/Karin `DropCoord`, Namek `9→11→12→13→10`, Xayda `17→18→20→19`, Siêu Thị `84` lọc `planet`, Cold, Nappa/Fide, Tương Lai, Doanh Trại, Khí Ga) chạy **Dijkstra** + vật lý cổng chống kẹt + phạt cạnh 30s + `/go <mapId>`, `/stopgo`.
  - `GameOps.cs` — API thao tác game chuẩn đi qua `ActionGate` (di chuyển chia bước `<=180px`, dùng đồ/đậu, nhặt đồ, SKH, NPC/menu theo `Fold()`, chọn khu vắng, đánh quái kiểm cooldown skill, trả lời captcha, hồi sinh).

## Lệnh build và kiểm chứng

```bat
build.bat           :: Build nhanh managed Release (.NET 10)
build.bat publish   :: Publish Single-File Trimmed win-x64 -> dist\NroClient250.exe
build.bat aot       :: Publish NativeAOT win-x64 (cần VS Desktop C++ workload)
run-test.bat        :: Chạy 25 test tự kiểm --selftest (Contract + DST) + smoke 15 frame ẩn
```

## Cách viết một tool mới

1. Tạo plugin trong `src/Mod/`, kế thừa `ModKit.ModPluginBase`.
2. Xin quyền ở tầng `LeaseTier.Task` trước khi hành động:
   ```csharp
   if (!ControlLease.TryAcquire("tool.myjob", LeaseTier.Task, 1500, nowMs)) return;
   ```
3. Dùng sẵn `MapRouter.Instance.GoTo(mapId)`, `GameOps.*`, và bắn tín hiệu về QLTK bằng `ModIpc.EmitSignal("DONE", detail)`.
4. Đăng ký 1 dòng trong `src/Mod/ModRegistry.cs` và build lại.
