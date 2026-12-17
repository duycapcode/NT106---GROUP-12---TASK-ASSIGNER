# Chatbot trợ lý TaskFlow (robot nổi)

Ngày: 16/12/2026. Trạng thái: đã duyệt ("Chỉ trả lời, làm luôn").

## Mục đích
Một trợ lý luôn có mặt trong khu làm việc: hỏi nhanh tình hình công việc và hỏi AI cách sắp xếp việc,
không phải mở từng trang. Là điểm nhấn demo cho phần AI của đồ án.

## Mục tiêu / không làm
- Có: robot (ảnh do nhóm cung cấp) nổi, kéo được, mặc định góc phải dưới; bấm mở ô chat.
- Có: nút hỏi nhanh do code tính (chính xác, tức thì); hỏi tự do bằng AI local, chữ hiện dần.
- Không: chatbot không tạo, sửa hay xoá task. Chỉ trả lời và đưa liên kết để người dùng tự mở task.
- Chống mục tiêu: không được che nút gửi bình luận / ô chat nhóm; không được bịa số liệu đếm.

## Cách làm đã chọn
- Câu hỏi về số liệu (trễ hạn, sắp hạn, việc hôm nay, tiến độ) tính bằng code từ danh sách task
  (model 4B hay đếm sai). AI chỉ dùng cho câu hỏi tự do, nhận kèm bản tóm tắt task do frontend dựng
  (task hiện lưu ở trình duyệt, chưa có trong DB).
- Backend: `POST /api/ai/chat` (cần đăng nhập), trả chữ dần (stream) từ Ollama `/api/chat`
  (`think:false`), hoặc OpenAI-compatible khi đổi cấu hình. Mỗi người một luồng chat cùng lúc (409).
- Phương án đã loại: cho chatbot tự sửa task (model nhỏ dễ hiểu nhầm, sửa nhầm);
  chờ trả lời cả câu (10–25 giây trắng màn hình).

## Hành vi
- Robot: kéo để di chuyển, thả ra dạt vào mép trái/phải gần nhất, nhớ vị trí (localStorage);
  bấm mở/đóng; nhấn đúp về góc mặc định; chấm đỏ = số việc của tôi đã trễ hạn.
- Tự né: khi ngăn chi tiết task mở thì dời sang trái ngăn (màn hẹp thì ẩn); ở trang chat nhóm thì nâng lên.
- Ô chat: lời chào kèm số việc trễ/sắp hạn; nút hỏi nhanh; mã `TF-…` trong câu trả lời bấm được để mở task;
  nút dừng khi AI đang trả lời; xoá lịch sử; Esc đóng; điện thoại mở toàn màn hình.
- Chế độ Khách: nút hỏi nhanh dùng được, hỏi AI báo cần đăng nhập tài khoản thật.
