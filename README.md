# Hệ Thống Đặt Vé Sự Kiện Phân Tán (Đề tài 03)

Hệ thống đặt vé sự kiện bất đồng bộ sử dụng **.NET 10**, **ASP.NET Core Minimal API**, **RabbitMQ**, **SQL Server 2022** và **Docker Compose**.

## Kiến trúc hệ thống

```text
Client (Web App) -> Ticket API -> RabbitMQ -> Booking Worker -> SQL Server
                        |                                           ^
                        +---------------> SQL Server ---------------+
```

## Cấu trúc thư mục

- `src/Ticket.Shared`: Entities (`Event`, `User`, `Booking`, `OutboxMessage`, `ProcessedMessage`), DTOs, Contracts/Events, `TicketingDbContext` và cấu hình dùng chung.
- `src/Ticket.Api`: ASP.NET Core Minimal API xử lý tra cứu sự kiện (`GET /events`, `GET /events/{id}`), tiếp nhận đặt vé (`POST /bookings` -> `202 Accepted`), tra cứu trạng thái (`GET /bookings/{id}`, `GET /users/{userId}/bookings`), và Outbox BackgroundService đẩy sự kiện sang RabbitMQ với Publisher Confirms.
- `src/Booking.Worker`: Background Worker xử lý bất đồng bộ yêu cầu đặt vé từ RabbitMQ và cập nhật số lượng vé còn lại.
- `src/Ticket.Client`: Web App giao diện người dùng để xem sự kiện, đặt vé và theo dõi trạng thái xử lý.
- `tests/Ticket.Api.Tests`: Kiểm thử tích hợp cho các API và Outbox publisher.

## Cấu hình và chạy bằng Docker Compose

1. Tạo file `.env` từ file mẫu:
   ```powershell
   Copy-Item .env.example .env
   ```
   *(Cập nhật mật khẩu `MSSQL_SA_PASSWORD` và `RABBITMQ_PASS` nếu cần; mật khẩu SA SQL Server yêu cầu tối thiểu 8 ký tự gồm chữ hoa, chữ thường, số và ký tự đặc biệt).*

2. Khởi chạy SQL Server, RabbitMQ, Ticket API và Booking Worker:
   ```powershell
   docker compose up --build -d
   ```

   *(Có thể scale nhiều worker để kiểm tra mô hình Competing Consumers: `docker compose up -d --scale booking-worker=3`)*

3. Kiểm tra các cổng dịch vụ mặc định:
   - **Swagger API**: `http://localhost:5000/swagger`
   - **Health Check**: `http://localhost:5000/health`
   - **RabbitMQ Management UI**: `http://localhost:15672`
   - **SQL Server (SSMS)**: `localhost,1433` (user `sa`, mật khẩu trong `.env`)

4. Chạy bộ kiểm thử tự động:
   ```powershell
   dotnet test
   ```
