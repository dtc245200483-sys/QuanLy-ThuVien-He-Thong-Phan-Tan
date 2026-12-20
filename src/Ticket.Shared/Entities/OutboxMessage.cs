using System.ComponentModel.DataAnnotations;

namespace Ticket.Shared.Entities;

/// <summary>
/// Stores pending integration events so the API can recover if RabbitMQ is temporarily unavailable.
/// </summary>
public class OutboxMessage
{
    public Guid Id { get; set; }

    [MaxLength(200)]
    public string EventType { get; set; } = string.Empty;

    public string Payload { get; set; } = string.Empty;

    [MaxLength(64)]
    public string CorrelationId { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? PublishedAt { get; set; }

    public int RetryCount { get; set; }

    [MaxLength(500)]
    public string? LastError { get; set; }
}
