# GEMINI.md — NRO Client v250 Tool Base

## Tổng quan
Client nền NRO v250 thuần `.NET 10` Win32/GDI+ (`NroClient250.exe`) chuyên cho làm tool đa tab 24/7. Toàn bộ lớp `ModKit/` và `Mod/Core/` được viết mới sạch (clean-room).

## Lệnh build / test
- Managed Release: `dotnet build src\NroClientBase.csproj -c Release` (`build.bat`)
- Single-File Trimmed win-x64: `build.bat publish` -> `dist\NroClient250.exe`
- NativeAOT win-x64 (cần VS Desktop C++ workload): `build.bat aot`
- Full verify (25 selftest Contract + DST + headless smoke): `run-test.bat`

## Quy tắc bắt buộc khi viết tool mới trên repo này
1. **Không sửa `src/Engine/` hay `src/Game/`** — mọi tool viết trong `src/Mod/` qua `ModKit` và `Mod.Core` (`GameOps`, `MapRouter`, `SessionGuard`, `SurvivalGuard`), đăng ký tại `src/Mod/ModRegistry.cs`.
2. **Dùng đúng 4 trụ cột bảo vệ**:
   - Mọi thao tác từ luồng nền phải đi qua `FrameQueue.Enqueue(...)`.
   - Mọi thao tác giành quyền nhân vật phải xin `ControlLease.TryAcquire(owner, LeaseTier.Task, ttlMs, nowMs)`.
   - Mọi gói gửi mạng phải đi qua `GameOps` hoặc `ActionGate.TryPass(...)` để tránh spam disconnect.
   - Thông báo sự kiện về QLTK qua `ModIpc.EmitSignal(code, detail)`.
3. **TrimMode=full & NativeAOT-safe**: chỉ dùng `JsonDocument`/`Utf8JsonWriter`, không reflection; bỏ dấu tiếng Việt luôn dùng `ModConfig.Fold(s)` (vì `InvariantGlobalization=true`).
4. **Tránh xung đột `Math`**: NRO có class global `Math` che mất `System.Math`; luôn ghi rõ `System.Math`.
5. **Fail-closed Proxy & không lộ mật khẩu CLI**: proxy đi qua `ModProxy.Connect`, QLTK khởi chạy qua `--stdin-launch`.
6. **Cô lập đa tab**: log tách theo `session-[tag]-pid<PID>.log`, RMS per-account giữ trong RAM khi `ManagedMode=true`.
