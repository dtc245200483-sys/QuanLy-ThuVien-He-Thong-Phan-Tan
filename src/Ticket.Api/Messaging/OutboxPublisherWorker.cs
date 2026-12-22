using Ticket.Shared.Data;
using Ticket.Shared.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Ticket.Api.Messaging;

public class OutboxPublisherWorker(
    IServiceScopeFactory scopeFactory,
    IRabbitMqPublisher publisher,
    ILogger<OutboxPublisherWorker> logger) : BackgroundService
{
    private const int BatchSize = 20;
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ErrorRetryDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("OutboxPublisherWorker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = IdleDelay;

            try
            {
                var processed = await PublishPendingBatchAsync(stoppingToken);
                if (processed == BatchSize)
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Outbox publish cycle failed. Will retry in {DelaySeconds}s.", ErrorRetryDelay.TotalSeconds);
                delay = ErrorRetryDelay;
            }

            await Task.Delay(delay, stoppingToken);
        }

        logger.LogInformation("OutboxPublisherWorker stopped.");
    }

    public async Task<int> PublishPendingBatchAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        var pendingMessages = await db.OutboxMessages
            .Where(m => m.PublishedAt == null)
            .OrderBy(m => m.CreatedAt)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        foreach (var message in pendingMessages)
        {
            try
            {
                await publisher.PublishJsonAsync(
                    RabbitMqConstants.ExchangeName,
                    RabbitMqConstants.BookingRoutingKey,
                    message.Id,
                    message.CorrelationId,
                    message.Payload,
                    cancellationToken);

                message.PublishedAt = DateTimeOffset.UtcNow;
                message.LastError = null;
                await db.SaveChangesAsync(cancellationToken);

                logger.LogInformation(
                    "Published OutboxMessage {MessageId} to RabbitMQ with publisher confirm (CorrelationId: {CorrelationId}).",
                    message.Id, message.CorrelationId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                message.RetryCount += 1;
                message.LastError = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                await db.SaveChangesAsync(cancellationToken);

                logger.LogWarning(
                    ex,
                    "Failed to publish OutboxMessage {MessageId} (RetryCount: {RetryCount}, CorrelationId: {CorrelationId}).",
                    message.Id, message.RetryCount, message.CorrelationId);

                throw;
            }
        }

        return pendingMessages.Count;
    }
}
