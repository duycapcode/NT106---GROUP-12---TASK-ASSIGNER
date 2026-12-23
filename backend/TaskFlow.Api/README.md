# TaskFlow.Api

## Cấu trúc thư mục

```
TaskFlow.Api/
├── Controllers/                 # controller xử lý request từ frontend và trả response;
│   ├── AuthController.cs 
│   └── TestController.cs
├── Data/                        
│   └── AppDbContext.cs          # DbContext ánh xạ các model tới database PostgreSQL.
├── Models/                      # Các model ánh xạ tới các bảng trong database.
│   ├── File.cs
│   ├── Notifications.cs
│   ├── Project_Messages.cs
│   ├── ProjectMembers.cs
│   ├── Projects.cs
│   ├── Task_Messages.cs
│   ├── Tasks.cs
│   └── Users.cs
├── Properties/
│   └── launchSettings.json
├── appsettings.Development.json
├── appsettings.json
├── Program.cs                   # Khởi tạo và cấu hình xử lý request, đăng ký DbContext, xác thực JWT, CORS policy và các controller.
├── TaskFlow.Api.csproj
├── TaskFlow.Api.http
└── README.md
```

## Luồng xác thực 
1. Frontend: người dùng đăng nhập 
2. Supabase Auth: xác thực người dùng và trả về access token (JWT)
3. Vue API service(api.ts): lấy jwt từ supabase Session và gắn vào header Authorization của request tới backend
4. ASP.NET Core API: nhận request, xác thực JWT, kiểm tra quyền truy cập và trả về dữ liệu JSON cho frontend.

## Luồng xử lý

Khi khởi động, `Program.cs` đăng ký `AppDbContext` với PostgreSQL thông qua Npgsql, cấu hình xác thực JWT, chính sách CORS và các controller. Với mỗi request, xử lý theo thứ tự:

1. Chuyển hướng sang HTTPS khi có HTTPS endpoint được cấu hình.
2. Áp dụng CORS policy `VuePolicy` (hiện chỉ cho phép origin `http://localhost:5173`).
3. Đọc và xác thực bearer token nếu request có token.
4. Kiểm tra `[Authorize]` trên action/controller được gọi.
5. Định tuyến tới controller và trả response JSON.

Token được xác thực theo `Supabase:Issuer`, audience `authenticated`, thời hạn và signing key lấy từ JWKS tại `<issuer>/.well-known/jwks.json`. JWKS được cache trong một giờ; API tải lại key khi cache hết hạn hoặc gặp `kid` chưa biết. Chỉ endpoint có `[Authorize]` mới yêu cầu đăng nhập.


## Cấu hình
API đọc các giá trị sau từ cấu hình .NET:

| Key | Mục đích |
| --- | --- |
| `ConnectionStrings:DefaultConnection` | Connection string PostgreSQL cho Npgsql. |
| `Supabase:Issuer` | Issuer dùng để xác thực JWT và tạo URL tải JWKS; giá trị này phải có khi khởi động. |

### Chuỗi kết nối Supabase: dùng cổng 6543

Cổng `5432` của pooler Supabase (chế độ *session*) giữ riêng một kết nối cho mỗi client và cả dự án chỉ có 15 chỗ,
dùng chung cho mọi máy đang chạy backend. Hết chỗ thì mọi API (gửi tin nhắn, tải nhóm...) lỗi:

```
XX000: (EMAXCONNSESSION) max clients reached in session mode - max clients are limited to pool_size: 15
```

Hãy dùng cổng `6543` (chế độ *transaction*: kết nối chỉ được mượn trong lúc chạy một transaction rồi trả lại) và giới hạn
số kết nối của mỗi backend. Đặt `ConnectionStrings:DefaultConnection` bằng user-secrets (không ghi vào file cấu hình),
chạy trong thư mục `backend/TaskFlow.Api`:

```powershell
dotnet user-secrets init
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=aws-1-ap-southeast-1.pooler.supabase.com;Port=6543;Database=postgres;Username=<user>;Password=<mật khẩu>;SSL Mode=Require;Trust Server Certificate=true;Maximum Pool Size=10;No Reset On Close=true"
```

- `Maximum Pool Size=10`: một backend dùng tối đa 10 kết nối (mặc định của Npgsql là 100); yêu cầu thứ 11 chờ chứ không lỗi.
- `No Reset On Close=true`: Npgsql khuyến nghị khi đi qua pooler chế độ transaction.
- Chế độ transaction không hỗ trợ LISTEN/NOTIFY, khoá advisory, `SET` theo phiên hay bảng tạm; code hiện tại không dùng những thứ này
  (chỉ dùng transaction thường qua `BeginTransactionAsync`).
- Chạy migration (`dotnet ef database update`) thì tạm dùng lại cổng `5432`.


