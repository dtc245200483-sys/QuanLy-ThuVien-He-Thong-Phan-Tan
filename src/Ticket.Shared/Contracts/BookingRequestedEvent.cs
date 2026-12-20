namespace Ticket.Shared.Contracts;

public record BookingRequestedEvent(
    Guid MessageId,
    Guid BookingId,
    Guid EventId,
    Guid UserId,
    int Quantity,
    string CorrelationId,
    DateTimeOffset RequestedAt
);
