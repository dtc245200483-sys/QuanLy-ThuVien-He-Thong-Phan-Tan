using System.ComponentModel.DataAnnotations;

namespace Ticket.Shared.Entities;

/// <summary>
/// Tracks processed RabbitMQ message IDs to ensure idempotent handling in the worker.
/// </summary>
public class ProcessedMessage
{
    [Key]
    public Guid MessageId { get; set; }

    [MaxLength(100)]
    public string ConsumerName { get; set; } = string.Empty;

    public DateTimeOffset ProcessedAt { get; set; } = DateTimeOffset.UtcNow;
}
