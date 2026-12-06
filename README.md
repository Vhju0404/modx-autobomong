# MOD X · H TEAM — Auto Nhiệm Vụ Bò Mộng v2.5.0 (Clean-Room Hybrid)

Tool tự động chạy Nhiệm Vụ Hàng Ngày Bò Mộng 24/7 trên kiến trúc **Clean-Room v2.5.0 Hybrid**:
- **Go QLTK (`ModX_HTeam_AutoBoMong.exe`)**: Web UI `127.0.0.1:20289`, NDJSON Hub `127.0.0.1:20288`, `DailyDispatcher` ghép cặp 1-N cùng server, Watchdog 24/7, Smart Maintenance, Captcha Solver, Telegram Bot.
- **Chế độ 1 — 👁 Hiện tab (`game\NroClient250.exe`, .NET 10 Win32)**: Mở cửa sổ nhẹ để giám sát trực tiếp hoặc cầm tay.
- **Chế độ 2 — 👻 Ẩn tab (`game\nro-swarm.exe`, Rust Tokio IOCP Multi-Session)**: 1 tiến trình duy nhất gánh hàng trăm acc (~1 MB RAM/acc, 0 cửa sổ, 0 GDI).

## Tính năng chính
- Đủ 3 vai trò đồng bộ qua `DailyDispatcher`: **Acc Chính Làm NV**, **Acc Phụ Nhả Vàng**, **Acc Phụ Clone** (tự ghép cặp 1-N theo server, giữ cặp khi hồi sinh).
- Đủ 4 loại nhiệm vụ Bò Mộng: **Pem quái** (67 mẫu quái + nhận diện map khóa theo nhiệm vụ chính), **Nhặt vàng** (3 chế độ + tự phát hiện server không rơi vàng), **Hạ người (Clone)**, **Săn ăn trộm** (quét khu đông Siêu thị / Đảo Kamê + hồi KI tại nhà).
- Tự reset 00:00 mỗi ngày, nghỉ lag theo cấp số nhân, bảo trì thông minh, chống hủy dồn gây captcha.

## Chạy nhanh
1. Giải nén ZIP bản phát hành.
2. Mở `ModX_HTeam_AutoBoMong.exe` (giao diện mở tại `http://127.0.0.1:20289`).
3. Thêm acc, gán vai trò / kịch bản, bấm **▶ Chạy** hoặc **▶ Bật Auto Xoay Vòng** rồi chọn **[1] Hiện tab** hoặc **[2] Ẩn tab (Siêu nhẹ)**.
