using System.ComponentModel.DataAnnotations;

namespace Ticket.Shared.Entities;

public class Event
{
    public Guid Id { get; set; }

    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(200)]
    public string Venue { get; set; } = string.Empty;

    public DateTimeOffset EventDate { get; set; }

    [MaxLength(100)]
    public string Category { get; set; } = string.Empty;

    [MaxLength(1000)]
    public string Description { get; set; } = string.Empty;

    public int TotalTickets { get; set; }

    public int AvailableTickets { get; set; }

    public decimal Price { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<Booking> Bookings { get; set; } = [];
}
