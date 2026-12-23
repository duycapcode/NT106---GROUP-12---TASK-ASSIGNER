# TaskFlow Desktop

App desktop (Electron) của TaskFlow. App chỉ là cửa sổ mở giao diện do **máy chủ TaskFlow chung**
phục vụ; dữ liệu và AI đều chạy trên máy chủ, nên máy người dùng không cần cài Ollama hay .NET.

```
[App desktop] ──http──▶ [Máy chủ: backend :7000 + giao diện + Ollama] ──▶ Supabase (DB, đăng nhập)
```

## 1. Bật máy chủ (một máy trong nhóm)

Cần: .NET 10, Node.js, [Ollama](https://ollama.com), chuỗi kết nối DB trong user-secrets như khi chạy backend thường.

```powershell
cd frontend; npm install
$env:VITE_API_ORIGIN = 'same-origin'; npm run build   # build giao diện vào frontend/dist, gọi API về đúng máy chủ đã mở trang
cd ..\backend\TaskFlow.Api
dotnet run --launch-profile server              # nghe ở 0.0.0.0:7000 cho cả mạng LAN
```

Khi backend khởi động, AI tự chuẩn bị (`Services/OllamaStarter.cs`):

- Ollama chưa chạy thì tự chạy `ollama serve`.
- Chưa có model (`Ai:Model`, mặc định `qwen3.5:4b`, khoảng 3,4 GB) thì tự tải ở lần đầu.
- Nạp sẵn model vào RAM để câu hỏi đầu không phải chờ.

Xem trạng thái: <http://localhost:7000/api/ai/status> (`"ready": true` là AI đã sẵn sàng).
Tắt tự động bằng `"Ai": { "AutoStart": false }`.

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
