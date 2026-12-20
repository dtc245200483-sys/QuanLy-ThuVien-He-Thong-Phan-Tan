# Hệ Thống Đặt Vé Sự Kiện Phân Tán (Đề tài 03)

Hệ thống đặt vé sự kiện bất đồng bộ sử dụng **.NET 10**, **ASP.NET Core Minimal API**, **RabbitMQ**, **SQL Server** và **Docker Compose**.

## Kiến trúc hệ thống

```text
Client (Web App) -> Ticket API -> RabbitMQ -> Booking Worker -> SQL Server
                        |                                           ^
                        +---------------> SQL Server ---------------+
```

## Cấu trúc thư mục

- `src/Ticket.Shared`: Entities, Contracts/Events, Enum trạng thái và cấu hình dùng chung.
- `src/Ticket.Api`: ASP.NET Core Minimal API xử lý tra cứu sự kiện, nhận yêu cầu đặt vé (`Pending`), đẩy sự kiện qua RabbitMQ.
- `src/Booking.Worker`: Background Worker xử lý bất đồng bộ yêu cầu đặt vé từ RabbitMQ và cập nhật số lượng vé còn lại.
- `src/Ticket.Client`: Web App giao diện người dùng để xem sự kiện, đặt vé và theo dõi trạng thái xử lý.
