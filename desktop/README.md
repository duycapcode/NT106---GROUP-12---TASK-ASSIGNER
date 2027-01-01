# TaskFlow Desktop

App desktop (Electron) của TaskFlow. App chỉ là cửa sổ mở giao diện do **máy chủ TaskFlow chung**
phục vụ; máy chủ lo dữ liệu và gọi AI, nên máy người dùng không cần cài .NET hay có API key.

```
[App desktop] ──http──▶ [Máy chủ: backend :7000 + giao diện] ──▶ Supabase (DB, đăng nhập)
                                                         └──▶ Gemini API (AI)
```

## 1. Bật máy chủ (một máy trong nhóm)

Cần: .NET 10, Node.js, API key của [Gemini](https://aistudio.google.com/apikey), chuỗi kết nối DB trong user-secrets như khi chạy backend thường.

```powershell
cd frontend; npm install
$env:VITE_API_ORIGIN = 'same-origin'; npm run build   # build giao diện vào frontend/dist, gọi API về đúng máy chủ đã mở trang
cd ..\backend\TaskFlow.Api
dotnet run --launch-profile server              # nghe ở 0.0.0.0:7000 cho cả mạng LAN
```

### AI

AI gọi Gemini qua API. Lưu key trên máy chủ bằng user-secrets, **không ghi vào file trong kho code**:

```powershell
cd backend\TaskFlow.Api
dotnet user-secrets set "Ai:ApiKey" (Read-Host "Dan API key") | Out-Null
```

Khởi động lại backend rồi xem <http://localhost:7000/api/ai/status>: `"ready": true` là dùng được.

- Mỗi người hỏi AI tối đa `UserPerMinute` lần/phút (mặc định 8), vì gói miễn phí chỉ có 15 lượt/phút cho cả máy chủ.
- Model chính quá tải hoặc hết lượt thì tự chuyển sang `FallbackModel`.
- Model và địa chỉ API nằm trong mục `Ai` của `appsettings.json`. Nhà cung cấp khác có API kiểu OpenAI thì đổi `BaseUrl`,
  `Model` và `ReasoningEffort` (để trống nếu model không hỗ trợ).
- Câu hỏi, công việc và tin nhắn dùng để trả lời được gửi tới Google. Ở gói miễn phí, Google được dùng dữ liệu đó để cải
  thiện sản phẩm, nên chỉ dùng dữ liệu thử.
- Hết lượt gọi của gói thì app báo hết lượt; các câu tính từ dữ liệu (hạn, ai làm, đếm việc) vẫn trả lời được.

Máy khác trong mạng muốn vào được thì mở cổng 7000 trên Windows Firewall (PowerShell quyền Admin):

```powershell
New-NetFirewallRule -DisplayName "TaskFlow 7000" -Direction Inbound -Protocol TCP -LocalPort 7000 -Action Allow
```

## 2. Chạy / đóng gói app

```powershell
cd desktop
npm install
npm install-scripts approve electron electron-winstaller   # npm 12 chặn bước tải Electron nếu chưa cho phép
npm start                    # chạy thử
npm run dist                 # tạo bộ cài: desktop/release/TaskFlow Setup 1.0.0.exe
```

## 3. Dùng app

Lần đầu mở, app hỏi **địa chỉ máy chủ**:

- Cùng máy với máy chủ: `localhost:7000`
- Máy khác: IP của máy chủ, ví dụ `192.168.1.10:7000` (cùng Wi-Fi) hoặc IP Radmin VPN.

Bấm **Kiểm tra** để xem đúng máy chủ và AI đã chạy chưa. Đổi máy chủ sau: menu **TaskFlow → Đổi máy chủ…**
Địa chỉ được lưu ở `%APPDATA%\TaskFlow\config.json`.

### Thông báo công việc trên Windows

Khi app đang mở (kể cả thu nhỏ), việc được giao, đổi trạng thái, có bình luận hoặc sắp đến hạn sẽ hiện ở góc màn hình.
Bật/tắt và gửi thử ở **Cài đặt → Thông báo**. Đóng hẳn app thì không nhận được.
