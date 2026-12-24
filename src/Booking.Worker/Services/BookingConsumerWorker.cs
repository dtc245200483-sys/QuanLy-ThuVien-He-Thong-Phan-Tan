using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Ticket.Shared.Contracts;
using Ticket.Shared.Messaging;

namespace Booking.Worker.Services;

public class BookingConsumerWorker(
    IOptions<RabbitMqOptions> options,
    BookingProcessor processor,
    ILogger<BookingConsumerWorker> logger) : BackgroundService
{
    private readonly RabbitMqOptions _options = options.Value;
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("BookingConsumerWorker starting...");

        while (!stoppingToken.IsCancellationRequested)
        {
            IConnection? connection = null;
            IChannel? channel = null;

            try
            {
                var factory = new ConnectionFactory
                {
                    HostName = _options.Host,
                    Port = _options.Port,
                    UserName = _options.UserName,
                    Password = _options.Password,
                    VirtualHost = _options.VirtualHost,
                    AutomaticRecoveryEnabled = true
                };

                connection = await factory.CreateConnectionAsync(stoppingToken);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await RabbitMqTopology.DeclareAsync(channel, stoppingToken);
                await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, stoppingToken);

                var connectionClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.ConnectionShutdownAsync += (_, args) =>
                {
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

                logger.LogInformation(
                    "BookingConsumerWorker listening on queue '{Queue}' at {Host}:{Port}.",
                    RabbitMqConstants.BookingQueue, _options.Host, _options.Port);

                using var reg = stoppingToken.Register(() => connectionClosed.TrySetResult());
                await connectionClosed.Task;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "RabbitMQ consumer connection error. Retrying in {DelaySeconds}s...",
                    ReconnectDelay.TotalSeconds);
            }
            finally
            {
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
        BookingRequestedEvent? payload;
        try
        {
            var json = Encoding.UTF8.GetString(ea.Body.Span);
            payload = JsonSerializer.Deserialize<BookingRequestedEvent>(json);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Invalid JSON payload on DeliveryTag {DeliveryTag}; sending to DLQ.", ea.DeliveryTag);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
            return;
        }

        if (payload is null)
        {
            logger.LogError("Empty payload on DeliveryTag {DeliveryTag}; sending to DLQ.", ea.DeliveryTag);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
            return;
        }

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["CorrelationId"] = payload.CorrelationId,
            ["BookingId"] = payload.BookingId,
            ["MessageId"] = payload.MessageId
        });

        try
        {
            var outcome = await processor.ProcessAsync(payload, stoppingToken);

            if (outcome == BookingProcessOutcome.BookingNotFound)
            {
                logger.LogWarning("Booking {BookingId} missing; routing message to DLQ.", payload.BookingId);
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
                return;
            }

            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            logger.LogError(
                ex,
                "Transient error processing Booking {BookingId} (DeliveryTag {DeliveryTag}); requeuing.",
                payload.BookingId, ea.DeliveryTag);

            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, stoppingToken);
        }
    }
}
