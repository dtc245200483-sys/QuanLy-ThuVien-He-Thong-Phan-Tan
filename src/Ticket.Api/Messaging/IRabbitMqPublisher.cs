namespace Ticket.Api.Messaging;

public interface IRabbitMqPublisher
{
    Task PublishJsonAsync(
        string exchange,
        string routingKey,
        Guid messageId,
        string correlationId,
        string jsonPayload,
        CancellationToken cancellationToken = default);
}
