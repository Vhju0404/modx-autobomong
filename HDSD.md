# Hướng Dẫn Sử Dụng — MOD X · H TEAM Auto Bò Mộng v2.5.0

## 1. Kiến trúc 2 chế độ chạy
Khi bấm **▶ Chạy** hoặc **▶ Bật Auto Xoay Vòng**, tool mở hộp thoại chọn:
1. **👁 Chạy hiện tab**: Dùng `game\NroClient250.exe` (.NET 10 Win32), phù hợp khi muốn xem trực tiếp hoặc thao tác tay.
2. **👻 Chạy ẩn tab (Siêu nhẹ)**: Dùng 1 tiến trình duy nhất `game\nro-swarm.exe` (Rust IOCP Multi-Session), tốn ~1 MB RAM/acc, tối ưu treo 24/7 trên PC/VPS.

## 2. Thiết lập 3 vai trò
- **Acc Làm NV (`role=0`)**: Tự bay Rừng Karin (Map 47), đối thoại Bò Mộng (NPC 17), chọn cấp độ Dễ / Khó / Siêu khó, thực thi Pem quái / Nhặt vàng / Hạ người / Săn ăn trộm, nhận thưởng và tự reset 00:00 ngày mới.
- **Acc Nhả Vàng (`role=1`)**: Đứng sẵn điểm chờ (mặc định Vách núi gần nhà K7), chỉ thực hiện nhả vàng khi QLTK ghép cặp có acc khách vào cùng khu.
- **Acc Clone (`role=2`)**: Đứng sẵn điểm chờ bật cờ đen để phục vụ nhiệm vụ Hạ người cùng server.

## 3. Khuyến nghị Proxy & VPS
- Khuyến nghị 1–3 acc / 1 proxy sạch (HTTP hoặc SOCKS5); cấu hình tại tab **Proxy Manager**.
- Dữ liệu mật khẩu mã hóa AES-256-GCM lưu cục bộ trong thư mục `data/` (không gửi ra ngoài).
