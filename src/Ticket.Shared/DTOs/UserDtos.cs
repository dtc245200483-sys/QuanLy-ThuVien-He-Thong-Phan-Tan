namespace Ticket.Shared.DTOs;

public record UserSummaryDto(
    Guid Id,
    string FullName,
    string Email,
    string PhoneNumber
);
