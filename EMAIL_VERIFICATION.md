# Xác minh email

Ứng dụng gửi thư xác minh qua SMTP khi người dùng đăng ký hoặc thay đổi email. Quản trị viên cấu hình SMTP và đặt `FrontendUrl` thành địa chỉ giao diện mà người dùng truy cập. Khi dùng Docker Compose triển khai, đặt `APP_ORIGIN` thành địa chỉ đó.

## Điều kiện đăng nhập

Đăng ký bằng email và mật khẩu tạo tài khoản chờ xác minh, không cấp cookie đăng nhập. Người dùng mở thư, xác minh tại `/verify-email`, rồi đăng nhập tại `/login`. Tài khoản chưa xác minh bị từ chối đăng nhập và các phiên cũ của tài khoản đó cũng bị thu hồi khi kiểm tra. Đăng nhập bằng Google dùng email đã được Google xác minh nên không yêu cầu thêm thư xác minh của ứng dụng.

SMTP phải hoạt động để người dùng đăng ký bằng email có thể hoàn tất xác minh và truy cập ứng dụng. Nếu chưa nhận được thư, người dùng có thể yêu cầu gửi lại từ trang đăng nhập. Endpoint công khai trả thông báo chung, có CSRF, giới hạn tần suất và thời gian chờ gửi lại.

## Kiểm tra phiên trên máy chủ frontend

SvelteKit kiểm tra cookie với API trước khi phục vụ các trang ứng dụng và các tài nguyên JavaScript/CSS dành cho ứng dụng. Khách chưa đăng nhập được chuyển về `/login`. Chỉ các trang đăng nhập, đăng ký và xác minh email được phục vụ công khai.

Biến `AUTH_API_ORIGIN` chỉ được đọc bởi máy chủ frontend, mặc định `http://127.0.0.1:5000` khi chạy cục bộ. Trong Compose, máy chủ frontend dùng `http://api:8080`. Nếu dùng API ở cổng khác, đặt biến này trong tiến trình chạy frontend. Không đặt tiền tố `PUBLIC_` hoặc `VITE_`, không đưa địa chỉ nội bộ vào bundle trình duyệt. Biến trong file `.env` của Compose không tự trở thành biến môi trường cho lệnh `pnpm dev` chạy trực tiếp.

## Cấu hình SMTP

| Biến cho `dotnet run` | Biến trong `.env` của Compose | Giá trị |
|---|---|---|
| `EmailVerification__Smtp__Host` | `SMTP_HOST` | Máy chủ SMTP |
| `EmailVerification__Smtp__Port` | `SMTP_PORT` | Mặc định `587` |
| `EmailVerification__Smtp__EnableSsl` | `SMTP_ENABLE_SSL` | Mặc định `true`, dùng STARTTLS |
| `EmailVerification__Smtp__Username` | `SMTP_USERNAME` | Tên đăng nhập SMTP nếu máy chủ yêu cầu |
| `EmailVerification__Smtp__Password` | `SMTP_PASSWORD` | Mật khẩu SMTP, lưu bằng biến môi trường hoặc secret manager |
| `EmailVerification__Smtp__FromEmail` | `SMTP_FROM_EMAIL` | Email người gửi đã được nhà cung cấp chấp nhận |
| `EmailVerification__Smtp__FromName` | `SMTP_FROM_NAME` | Mặc định `Logonexus` |
| `EmailVerification__Smtp__TimeoutSeconds` | `SMTP_TIMEOUT_SECONDS` | Mặc định `15`, từ `1` đến `120` giây |

SMTP dùng STARTTLS qua `System.Net.Mail.SmtpClient`. Chọn cổng STARTTLS của nhà cung cấp, thường là 587. Kết nối TLS ngầm trên cổng 465 không được bộ gửi này hỗ trợ. Giữ xác thực chứng chỉ TLS mặc định. Cấu hình cả username và password khi dùng xác thực SMTP. File `.env` được Compose đọc, lệnh `dotnet run` cần các biến cấu hình .NET trong bảng.

Ở Production, thư chỉ gửi khi bật TLS. Khi thiếu cấu hình hoặc dịch vụ SMTP lỗi, máy chủ ứng dụng vẫn khởi động. Tài khoản đã tạo được giữ lại để người dùng gửi lại thư sau khi dịch vụ khôi phục. API không trả nội dung lỗi SMTP hoặc liên kết xác minh. Nhật ký ứng dụng không ghi token hoặc mật khẩu SMTP.

## Hộp thư thử cục bộ

Với một SMTP sink chạy trên máy tại cổng 1025, đặt môi trường ứng dụng thành `Testing` hoặc `Development`, host `127.0.0.1`, port `1025`, `EnableSsl=false`, `FromEmail=no-reply@logonexus.test`. Để trống username và password. Thư được xem trong giao diện hộp thư của sink rồi mở liên kết như người dùng. Các giá trị này dành cho môi trường thử có hộp thư cục bộ.

Liên kết trong thư trỏ đến `/verify-email` trên `FrontendUrl`, với token nằm trong fragment sau dấu `#`. Người dùng mở trang rồi bấm xác minh để gửi token bằng POST. Máy chủ SMTP và hộp thư người nhận vẫn nhận liên kết đầy đủ, vì vậy cần giới hạn quyền truy cập hộp thư và không đưa thư thô vào báo cáo kiểm thử.

Để kiểm tra luồng cục bộ, đăng ký một địa chỉ trong hộp thư thử, kiểm tra tài khoản chưa thể đăng nhập hoặc mở `/tasks`, rồi mở liên kết trong thư và bấm xác minh. Sau đó đăng nhập lại và kiểm tra giao diện ứng dụng. Có thể yêu cầu thư mới ở `/login?verify=1` khi liên kết hết hạn.
