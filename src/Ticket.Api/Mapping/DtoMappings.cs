using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;

namespace Ticket.Api.Mapping;

public static class DtoMappings
{
    public static EventSummaryDto ToSummaryDto(this Event ev) =>
        new(
            ev.Id,
            ev.Title,
            ev.Venue,
            ev.EventDate,
            ev.Category,
            ev.TotalTickets,
            ev.AvailableTickets,
            ev.Price
        );

    public static EventDetailDto ToDetailDto(this Event ev) =>
        new(
            ev.Id,
            ev.Title,
            ev.Venue,
            ev.EventDate,
            ev.Category,
            ev.Description,
            ev.TotalTickets,
            ev.AvailableTickets,
            ev.Price,
            ev.CreatedAt
        );

    public static UserSummaryDto ToSummaryDto(this User user) =>
        new(
            user.Id,
            user.FullName,
            user.Email,
            user.PhoneNumber
        );

    public static BookingDetailDto ToDetailDto(this Booking booking) =>
        new(
            booking.Id,
            booking.EventId,
            booking.Event?.Title ?? string.Empty,
            booking.Event?.Venue ?? string.Empty,
            booking.Event?.EventDate ?? DateTimeOffset.MinValue,
            booking.UserId,
            booking.User?.FullName ?? string.Empty,
            booking.User?.Email ?? string.Empty,
            booking.Quantity,
            booking.Status.ToString(),
            booking.RejectionReason,
            booking.CorrelationId,
            booking.RequestedAt,
            booking.ProcessedAt,
            booking.CancelledAt
        );
}
