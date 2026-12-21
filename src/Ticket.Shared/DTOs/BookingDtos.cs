namespace Ticket.Shared.DTOs;

public record CreateBookingRequest(
    Guid EventId,
    Guid UserId,
    int Quantity = 1
);

public record CreateBookingResponse(
    Guid BookingId,
    Guid EventId,
    Guid UserId,
    int Quantity,
    string Status,
    string CorrelationId,
    DateTimeOffset RequestedAt,
    string Message
);

public record BookingDetailDto(
    Guid Id,
    Guid EventId,
    string EventTitle,
    string Venue,
    DateTimeOffset EventDate,
    Guid UserId,
    string UserFullName,
    string UserEmail,
    int Quantity,
    string Status,
    string? RejectionReason,
    string CorrelationId,
    DateTimeOffset RequestedAt,
    DateTimeOffset? ProcessedAt,
    DateTimeOffset? CancelledAt
);
