namespace Ticket.Shared.DTOs;

public record EventSummaryDto(
    Guid Id,
    string Title,
    string Venue,
    DateTimeOffset EventDate,
    string Category,
    int TotalTickets,
    int AvailableTickets,
    decimal Price
);

public record EventDetailDto(
    Guid Id,
    string Title,
    string Venue,
    DateTimeOffset EventDate,
    string Category,
    string Description,
    int TotalTickets,
    int AvailableTickets,
    decimal Price,
    DateTimeOffset CreatedAt
);
