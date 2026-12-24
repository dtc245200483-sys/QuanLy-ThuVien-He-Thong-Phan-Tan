# Tài liệu Kiến trúc & Báo cáo Hệ thống Đặt Vé Sự Kiện Phân Tán (Đề tài 03)

## 1. Tổng quan bài toán & Kiến trúc hệ thống

Hệ thống cho phép người dùng tra cứu danh sách sự kiện, xem số vé còn lại, gửi yêu cầu đặt vé và theo dõi trạng thái xử lý bất đồng bộ. Việc tách phần tiếp nhận HTTP (`Ticket.Api`) khỏi phần xử lý tồn kho (`Booking.Worker`) thông qua **RabbitMQ** giúp hệ thống:
- Không nghẽn luồng HTTP khi có tải đột biến (API trả ngay `202 Accepted` ở trạng thái `Pending`).
- Chịu lỗi theo thời gian: Worker tắt tạm thời không làm mất yêu cầu (hàng đợi giữ lại); RabbitMQ tắt tạm thời không làm mất đơn (Outbox giữ lại).
- Mở rộng độc lập: Có thể tăng số lượng `Booking.Worker` (`--scale booking-worker=3`) theo mô hình *Competing Consumers* mà không cần sửa `Ticket.Api`.

### Sơ đồ kiến trúc tổng thể

```mermaid
flowchart LR
    Client["Ticket.Client (Web App)"] -->|"HTTP/REST + CorrelationId"| Api["Ticket.Api (Minimal API)"]
    Api -->|"Lưu Pending + OutboxMessage (Transaction)"| Db[("SQL Server 2022")]
    Api -->|"OutboxPublisherWorker (Publisher Confirms)"| Exchange["RabbitMQ: ticketing.exchange"]
    Exchange -->|"booking.requested"| Queue["Queue: booking.requests (durable)"]
    Queue -->|"BasicConsume + Manual ACK (prefetch=1)"| Worker["Booking.Worker"]
    Queue -.->|"Vượt MaxRetries / Lỗi cấu trúc"| Dlx["ticketing.dlx -> booking.requests.dlq"]
    Worker -->|"Atomic UPDATE + ProcessedMessages (Transaction)"| Db
```

---

## 2. Thiết kế cơ sở dữ liệu (ERD)

Cơ sở dữ liệu sử dụng **SQL Server 2022**, gồm 5 bảng chính trong `TicketingDbContext`:

```mermaid
erDiagram
    Events ||--o{ Bookings : "has"
    Users ||--o{ Bookings : "places"

    Events {
        uniqueidentifier Id PK
        nvarchar Title
        nvarchar Venue
        datetimeoffset EventDate
        nvarchar Category
        nvarchar Description
        int TotalTickets
        int AvailableTickets
        decimal Price
        rowversion RowVersion
        datetimeoffset CreatedAt
    }

    Users {
        uniqueidentifier Id PK
        nvarchar FullName
        nvarchar Email UK
        nvarchar PhoneNumber
        datetimeoffset CreatedAt
    }

    Bookings {
        uniqueidentifier Id PK
        uniqueidentifier EventId FK
        uniqueidentifier UserId FK
        int Quantity
        nvarchar Status
        nvarchar RejectionReason
        nvarchar CorrelationId
        datetimeoffset RequestedAt
        datetimeoffset ProcessedAt
        datetimeoffset CancelledAt
    }

    OutboxMessages {
        uniqueidentifier Id PK
        nvarchar EventType
        nvarchar Payload
        nvarchar CorrelationId
        datetimeoffset CreatedAt
        datetimeoffset PublishedAt
        int RetryCount
        nvarchar LastError
    }

    ProcessedMessages {
        uniqueidentifier MessageId PK
        nvarchar ConsumerName
        datetimeoffset ProcessedAt
    }
```

### Điểm thiết kế quan trọng trên SQL Server
- **Filtered Unique Index trên `Bookings`**:
  - Tạo chỉ mục duy nhất trên `(UserId, EventId)` với điều kiện `[Status] = 'Pending'`.
  - Tác dụng: Chống race condition khi người dùng nhấn đặt vé 2 lần liên tiếp cùng lúc cho cùng 1 sự kiện (request thứ hai nhận `409 Conflict`), nhưng vẫn cho phép người dùng mua thêm vé trong một đơn mới sau khi đơn trước đã `Confirmed`.

---

## 3. Sơ đồ tuần tự luồng đặt vé bất đồng bộ

```mermaid
sequenceDiagram
    actor User as Người dùng / Client
    participant Api as Ticket.Api
    participant Db as SQL Server
    participant Outbox as OutboxPublisherWorker
    participant Rmq as RabbitMQ
    participant Worker as Booking.Worker

    User->>Api: POST /bookings (EventId, UserId, Quantity)
    Api->>Db: Transaction: INSERT Bookings(Pending) + OutboxMessages
    Db-->>Api: Commit OK
    Api-->>User: 202 Accepted (BookingId, Status=Pending, X-Correlation-Id)

    loop Mỗi 1s (khi có Outbox chưa gửi)
        Outbox->>Db: SELECT OutboxMessages WHERE PublishedAt IS NULL
        Outbox->>Rmq: BasicPublishAsync (Persistent=true, Publisher Confirms)
        Rmq-->>Outbox: Broker ACK (Confirm)
        Outbox->>Db: UPDATE OutboxMessages SET PublishedAt = NOW
    end

    Rmq-->>Worker: Deliver message (prefetch=1, autoAck=false)
    Worker->>Db: BeginTransaction + Check ProcessedMessages
    Worker->>Db: UPDATE Events SET AvailableTickets -= Quantity WHERE AvailableTickets >= Quantity
    alt affectedRows > 0
        Worker->>Db: UPDATE Bookings SET Status = Confirmed
    else affectedRows == 0
        Worker->>Db: UPDATE Bookings SET Status = Rejected
    end
    Worker->>Db: INSERT ProcessedMessages(MessageId) + Commit
    Worker-->>Rmq: BasicAckAsync

    User->>Api: GET /bookings/{id}
    Api->>Db: SELECT Booking
    Api-->>User: 200 OK (Confirmed hoặc Rejected)
```

---

## 4. Vòng đời trạng thái đặt vé (State Diagram)

```mermaid
stateDiagram-v2
    [*] --> Pending : POST /bookings (API tạo đơn)
    Pending --> Confirmed : Worker trừ vé thành công (AvailableTickets >= Quantity)
    Pending --> Rejected : Không đủ vé còn lại
    Confirmed --> Cancelled : POST /bookings/{id}/cancel (hoàn trả AvailableTickets)
    Rejected --> [*]
    Cancelled --> [*]
```

---

## 5. Các cơ chế chịu lỗi & Đảm bảo tính nhất quán (Phục vụ vấn đáp)

| Thành phần / Tình huống lỗi | Cơ chế xử lý trong hệ thống | Kết quả đạt được |
| :--- | :--- | :--- |
| **API lưu DB xong thì RabbitMQ tắt** | **Outbox Pattern + Publisher Confirms** (`OutboxPublisherWorker`) | Đơn vẫn được lưu `Pending` và trả `202 Accepted`. Outbox lưu lỗi vào `LastError`, tự động đẩy bù ngay khi RabbitMQ bật lại. Đảm bảo giao nhận *at-least-once*. |
| **Worker sập giữa chừng trước khi ACK** | **Manual ACK (`autoAck: false`)** + Queue `durable: true` + Message `Persistent` | DB chưa commit (tự rollback). RabbitMQ thấy mất kết nối của Worker nên giao lại thông điệp cho Worker khác xử lý tiếp. |
| **Worker commit DB xong nhưng sập trước khi ACK** | **Idempotent Consumer** (bảng `ProcessedMessages` khóa chính `MessageId` trong cùng Transaction) | RabbitMQ gửi lại message lần 2 -> Worker thấy `MessageId` đã tồn tại (hoặc vi phạm PK và rollback) -> bỏ qua và gửi `BasicAckAsync`, không bao giờ trừ vé 2 lần. |
| **2 người đặt cùng lúc 1 vé cuối cùng** | **Cập nhật nguyên tử** `ExecuteUpdateAsync` với điều kiện `AvailableTickets >= Quantity` | SQL Server khóa dòng khi cập nhật: đúng 1 giao dịch có `affectedRows = 1` (`Confirmed`), giao dịch còn lại `affectedRows = 0` (`Rejected`), tồn kho luôn >= 0. |
| **Message lỗi cấu trúc hoặc lỗi lặp nhiều lần** | **Bounded Retry (`x-retry-count`) + Dead-Letter Queue (`booking.requests.dlq`)** | Thử lại tối đa `MaxRetries` (mặc định 3 lần). Vượt ngưỡng hoặc JSON hỏng sẽ `BasicNack(requeue: false)` chuyển sang DLQ để tránh kẹt hàng đợi chính. |
| **Truy vết log xuyên suốt các service** | **Correlation ID** (`X-Correlation-Id` -> `OutboxMessage` -> RabbitMQ Header -> Worker Log Scope) | Tìm theo 1 `CorrelationId` là thấy toàn bộ vết từ lúc API tiếp nhận đến lúc Worker xử lý xong. |

---

## 6. Kịch bản kiểm thử thực tế (Demo khi thi)

### A. Kiểm thử tự động (`dotnet test`)
- `Ticket.Api.Tests`: 8 test cases kiểm tra `GET /events`, `GET /events/{id}`, `GET /users`, `POST /bookings` (`202 Accepted`, validation, chặn trùng `Pending`, `OutboxMessage`), `POST /bookings/{id}/cancel`, `GET /health`, và `OutboxPublisherWorker` (khi broker sống & khi broker chết).
- `Booking.Worker.Tests`: 8 test cases kiểm tra `BookingProcessor` (đủ vé, thiếu vé, gửi trùng `MessageId`, **2 luồng tranh chấp vé cuối cùng**), `DeliveryRetryHelper` (tăng `x-retry-count`, chuyển DLQ khi vượt ngưỡng) và `WorkerHealthCheck`.

### B. Kịch bản kiểm thử hệ thống với Docker Compose
1. **Khởi động hệ thống**: `docker compose up --build -d` -> Kiểm tra `docker compose ps` thấy `sqlserver`, `rabbitmq`, `booking-worker` đều `(healthy)`.
2. **Test luồng chuẩn**: Gọi `POST /bookings` cho sự kiện bình thường -> nhận `202 Pending`, sau 1–2s gọi `GET /bookings/{id}` thấy chuyển `Confirmed`, `AvailableTickets` giảm đúng `Quantity`.
3. **Test hết vé**: Gọi `POST /bookings` cho sự kiện còn `0` vé (hoặc đặt vượt số vé còn lại) -> Worker chuyển thành `Rejected` kèm lý do rõ ràng.
4. **Test Worker dừng hoạt động**: `docker compose stop booking-worker` -> gửi 3 request `POST /bookings` -> mở RabbitMQ UI (`http://localhost:15672`) thấy `Ready = 3` trong `booking.requests` -> chạy `docker compose start booking-worker` -> cả 3 đơn tự động được xử lý xong.
5. **Test RabbitMQ tạm dừng**: `docker compose stop rabbitmq` -> gửi `POST /bookings` -> API vẫn trả `202 Pending`, kiểm tra SSMS thấy bản ghi nằm trong `OutboxMessages` với `PublishedAt = NULL` -> chạy `docker compose start rabbitmq` -> sau vài giây `PublishedAt` được điền và Worker xác nhận đơn.
6. **Test mở rộng nhiều Worker**: `docker compose up -d --scale booking-worker=3` -> gửi hàng loạt request và quan sát log các container worker nhận chia đều từng message (`prefetchCount = 1`).
