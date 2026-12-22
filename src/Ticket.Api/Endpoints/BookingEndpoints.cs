using System.Text.Json;
using Ticket.Api.Mapping;
using Ticket.Api.Middleware;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Ticket.Api.Endpoints;

public static class BookingEndpoints
{
    private const int MaxTicketsPerBooking = 10;

    public static IEndpointRouteBuilder MapBookingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/bookings").WithTags("Bookings");

        group.MapPost("/", async (
            CreateBookingRequest request,
            HttpContext httpContext,
            TicketingDbContext db,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            var logger = loggerFactory.CreateLogger("Ticket.Api.Bookings");

            if (request.EventId == Guid.Empty || request.UserId == Guid.Empty)
            {
                return Results.BadRequest(new { error = "EventId và UserId không được để trống." });
            }

            if (request.Quantity is < 1 or > MaxTicketsPerBooking)
            {
                return Results.BadRequest(new
                {
                    error = $"Số lượng vé đặt mỗi lần phải từ 1 đến {MaxTicketsPerBooking}."
                });
            }

            var eventExists = await db.Events.AsNoTracking().AnyAsync(e => e.Id == request.EventId, ct);
            if (!eventExists)
            {
                return Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{request.EventId}'." });
            }

            var userExists = await db.Users.AsNoTracking().AnyAsync(u => u.Id == request.UserId, ct);
            if (!userExists)
            {
                return Results.NotFound(new { error = $"Không tìm thấy người dùng với ID '{request.UserId}'." });
            }

            var hasPendingBooking = await db.Bookings.AsNoTracking().AnyAsync(b =>
                b.UserId == request.UserId &&
                b.EventId == request.EventId &&
                b.Status == BookingStatus.Pending, ct);

            if (hasPendingBooking)
            {
                return Results.Conflict(new
                {
                    error = "Người dùng đang có yêu cầu đặt vé ở trạng thái Pending cho sự kiện này."
                });
            }

            var correlationId = httpContext.Items[CorrelationIdMiddleware.ItemKey]?.ToString()
                ?? Guid.NewGuid().ToString("N")[..16];
            var now = DateTimeOffset.UtcNow;

            var booking = new Booking
            {
                Id = Guid.NewGuid(),
                EventId = request.EventId,
                UserId = request.UserId,
                Quantity = request.Quantity,
                Status = BookingStatus.Pending,
                CorrelationId = correlationId,
                RequestedAt = now
            };

            var integrationEvent = new BookingRequestedEvent(
                MessageId: Guid.NewGuid(),
                BookingId: booking.Id,
                EventId: booking.EventId,
                UserId: booking.UserId,
                Quantity: booking.Quantity,
                CorrelationId: correlationId,
                RequestedAt: now
            );

            // Persist the outbox event in the same transaction so requests are never lost if RabbitMQ is temporarily down.
            var outboxMessage = new OutboxMessage
            {
                Id = integrationEvent.MessageId,
                EventType = nameof(BookingRequestedEvent),
                Payload = JsonSerializer.Serialize(integrationEvent),
                CorrelationId = correlationId,
                CreatedAt = now
            };

            await db.Bookings.AddAsync(booking, ct);
            await db.OutboxMessages.AddAsync(outboxMessage, ct);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
            {
                logger.LogWarning(
                    "Concurrent duplicate pending booking rejected by unique index for Event {EventId} and User {UserId} (CorrelationId: {CorrelationId})",
                    request.EventId, request.UserId, correlationId);

                return Results.Conflict(new
                {
                    error = "Người dùng đang có yêu cầu đặt vé ở trạng thái Pending cho sự kiện này."
                });
            }

            logger.LogInformation(
                "Created booking {BookingId} ({Quantity} ticket(s)) for Event {EventId} and User {UserId} with status Pending (CorrelationId: {CorrelationId})",
                booking.Id, booking.Quantity, booking.EventId, booking.UserId, correlationId);

            var response = new CreateBookingResponse(
                booking.Id,
                booking.EventId,
                booking.UserId,
                booking.Quantity,
                booking.Status.ToString(),
                correlationId,
                booking.RequestedAt,
                "Yêu cầu đặt vé đã được tiếp nhận và đang chờ xác nhận."
            );

            return Results.Accepted($"/bookings/{booking.Id}", response);
        })
        .WithName("CreateBooking")
        .WithSummary("Gửi yêu cầu đặt vé sự kiện (trả về 202 Pending)")
        .Produces<CreateBookingResponse>(StatusCodes.Status202Accepted)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}", async (
            Guid id,
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var booking = await db.Bookings
                .AsNoTracking()
                .Include(b => b.Event)
                .Include(b => b.User)
                .FirstOrDefaultAsync(b => b.Id == id, ct);

            return booking is null
                ? Results.NotFound(new { error = $"Không tìm thấy yêu cầu đặt vé với ID '{id}'." })
                : Results.Ok(booking.ToDetailDto());
        })
        .WithName("GetBookingById")
        .WithSummary("Tra cứu trạng thái yêu cầu đặt vé")
        .Produces<BookingDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/cancel", async (
            Guid id,
            TicketingDbContext db,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            var logger = loggerFactory.CreateLogger("Ticket.Api.Bookings");

            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(ct)
                : null;

            var booking = await db.Bookings
                .Include(b => b.Event)
                .Include(b => b.User)
                .FirstOrDefaultAsync(b => b.Id == id, ct);

            if (booking is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy yêu cầu đặt vé với ID '{id}'." });
            }

            if (booking.Status != BookingStatus.Confirmed)
            {
                return Results.Conflict(new
                {
                    error = $"Chỉ có thể hủy vé khi trạng thái là Confirmed (hiện tại: {booking.Status})."
                });
            }

            booking.Status = BookingStatus.Cancelled;
            booking.CancelledAt = DateTimeOffset.UtcNow;

            if (booking.Event is not null)
            {
                booking.Event.AvailableTickets = Math.Min(
                    booking.Event.TotalTickets,
                    booking.Event.AvailableTickets + booking.Quantity);
            }

            await db.SaveChangesAsync(ct);
            if (transaction is not null)
            {
                await transaction.CommitAsync(ct);
            }

            logger.LogInformation(
                "Booking {BookingId} cancelled; restored {Quantity} ticket(s) for Event {EventId} (CorrelationId: {CorrelationId})",
                booking.Id, booking.Quantity, booking.EventId, booking.CorrelationId);

            return Results.Ok(booking.ToDetailDto());
        })
        .WithName("CancelBooking")
        .WithSummary("Hủy vé đã xác nhận và hoàn trả số vé còn lại (Confirmed -> Cancelled)")
        .Produces<BookingDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        return app;
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        for (Exception? current = ex.InnerException; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlEx && (sqlEx.Number == 2601 || sqlEx.Number == 2627))
            {
                return true;
            }
        }

        return false;
    }
}
