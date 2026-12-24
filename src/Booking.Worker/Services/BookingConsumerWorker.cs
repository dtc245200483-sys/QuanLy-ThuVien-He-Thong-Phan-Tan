using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Ticket.Shared.Contracts;
using Ticket.Shared.Messaging;

namespace Booking.Worker.Services;

public class BookingConsumerWorker(
    IOptions<RabbitMqOptions> rabbitOptions,
    IOptions<WorkerOptions> workerOptions,
    BookingProcessor processor,
    WorkerHealthState healthState,
    ILogger<BookingConsumerWorker> logger) : BackgroundService
{
    private readonly RabbitMqOptions _rabbitOptions = rabbitOptions.Value;
    private readonly WorkerOptions _workerOptions = workerOptions.Value;
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("BookingConsumerWorker starting (MaxRetries: {MaxRetries})...", _workerOptions.MaxRetries);

        while (!stoppingToken.IsCancellationRequested)
        {
            IConnection? connection = null;
            IChannel? channel = null;

            try
            {
                var factory = new ConnectionFactory
                {
                    HostName = _rabbitOptions.Host,
                    Port = _rabbitOptions.Port,
                    UserName = _rabbitOptions.UserName,
                    Password = _rabbitOptions.Password,
                    VirtualHost = _rabbitOptions.VirtualHost,
                    AutomaticRecoveryEnabled = true
                };

                connection = await factory.CreateConnectionAsync(stoppingToken);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await RabbitMqTopology.DeclareAsync(channel, stoppingToken);
                await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, stoppingToken);

                var connectionClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.ConnectionShutdownAsync += (_, args) =>
                {
                    healthState.MarkDisconnected(args.ReplyText);
                    logger.LogWarning("RabbitMQ connection shut down: {ReplyText}", args.ReplyText);
                    connectionClosed.TrySetResult();
                    return Task.CompletedTask;
                };

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleDeliveryAsync(channel, ea, stoppingToken);
                };

                await channel.BasicConsumeAsync(
                    queue: RabbitMqConstants.BookingQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                healthState.MarkConnected();
                logger.LogInformation(
                    "BookingConsumerWorker listening on queue '{Queue}' at {Host}:{Port}.",
                    RabbitMqConstants.BookingQueue, _rabbitOptions.Host, _rabbitOptions.Port);

                using var reg = stoppingToken.Register(() => connectionClosed.TrySetResult());
                await connectionClosed.Task;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                healthState.MarkDisconnected(ex.Message);
                logger.LogWarning(
                    ex,
                    "RabbitMQ consumer connection error. Retrying in {DelaySeconds}s...",
                    ReconnectDelay.TotalSeconds);
            }
            finally
            {
                healthState.MarkDisconnected("disposing channel");

                if (channel is not null)
                {
                    await channel.DisposeAsync();
                }

                if (connection is not null)
                {
                    await connection.DisposeAsync();
                }
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(ReconnectDelay, stoppingToken);
            }
        }

        logger.LogInformation("BookingConsumerWorker stopped.");
    }

    private async Task HandleDeliveryAsync(
        IChannel channel,
        BasicDeliverEventArgs ea,
        CancellationToken stoppingToken)
    {
        var retryCount = DeliveryRetryHelper.GetRetryCount(ea.BasicProperties?.Headers);

        BookingRequestedEvent? payload;
        try
        {
            var json = Encoding.UTF8.GetString(ea.Body.Span);
            payload = JsonSerializer.Deserialize<BookingRequestedEvent>(json);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Invalid JSON payload on DeliveryTag {DeliveryTag}; routing directly to DLQ.", ea.DeliveryTag);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
            return;
        }

        if (payload is null)
        {
            logger.LogError("Empty payload on DeliveryTag {DeliveryTag}; routing directly to DLQ.", ea.DeliveryTag);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
            return;
        }

        var correlationId = ea.BasicProperties?.CorrelationId ?? payload.CorrelationId;

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["CorrelationId"] = correlationId,
            ["BookingId"] = payload.BookingId,
            ["MessageId"] = payload.MessageId,
            ["RetryCount"] = retryCount
        });

        try
        {
            var outcome = await processor.ProcessAsync(payload, stoppingToken);

            if (outcome == BookingProcessOutcome.BookingNotFound)
            {
                if (DeliveryRetryHelper.ShouldDeadLetter(retryCount, _workerOptions.MaxRetries))
                {
                    logger.LogError(
                        "Booking {BookingId} still not found after {RetryCount} retries; sending to DLQ.",
                        payload.BookingId, retryCount);
                    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
                }
                else
                {
                    await RepublishForRetryAsync(channel, ea, retryCount + 1, "Booking not found yet", stoppingToken);
                }

                return;
            }

            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            if (DeliveryRetryHelper.ShouldDeadLetter(retryCount, _workerOptions.MaxRetries))
            {
                logger.LogError(
                    ex,
                    "Booking {BookingId} exceeded max retries ({MaxRetries}); routing message to DLQ '{Dlq}'.",
                    payload.BookingId, _workerOptions.MaxRetries, RabbitMqConstants.DeadLetterQueue);

                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
                return;
            }

            logger.LogWarning(
                ex,
                "Transient error processing Booking {BookingId} (Retry {NextRetry}/{MaxRetries}). Scheduling retry.",
                payload.BookingId, retryCount + 1, _workerOptions.MaxRetries);

            await RepublishForRetryAsync(channel, ea, retryCount + 1, ex.Message, stoppingToken);
        }
    }

    private async Task RepublishForRetryAsync(
        IChannel channel,
        BasicDeliverEventArgs ea,
        int nextRetryCount,
        string errorMessage,
        CancellationToken stoppingToken)
    {
        if (_workerOptions.RetryDelayMs > 0)
        {
            await Task.Delay(_workerOptions.RetryDelayMs * nextRetryCount, stoppingToken);
        }

        var retryProps = DeliveryRetryHelper.BuildRetryProperties(ea.BasicProperties, nextRetryCount, errorMessage);

        await channel.BasicPublishAsync(
            exchange: RabbitMqConstants.ExchangeName,
            routingKey: RabbitMqConstants.BookingRoutingKey,
            mandatory: false,
            basicProperties: retryProps,
            body: ea.Body,
            cancellationToken: stoppingToken);

        await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
    }
}
