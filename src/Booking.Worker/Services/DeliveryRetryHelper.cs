using System.Text;
using RabbitMQ.Client;

namespace Booking.Worker.Services;

public static class DeliveryRetryHelper
{
    public const string RetryCountHeader = "x-retry-count";
    public const string LastErrorHeader = "x-last-error";

    public static int GetRetryCount(IDictionary<string, object?>? headers)
    {
        if (headers is null || !headers.TryGetValue(RetryCountHeader, out var raw) || raw is null)
        {
            return 0;
        }

        return raw switch
        {
            int i => i,
            long l => (int)l,
            short s => s,
            byte b => b,
            byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var parsed) => parsed,
            string str when int.TryParse(str, out var parsed) => parsed,
            _ => 0
        };
    }

    public static bool ShouldDeadLetter(int currentRetryCount, int maxRetries) =>
        currentRetryCount >= maxRetries;

    public static BasicProperties BuildRetryProperties(
        IReadOnlyBasicProperties? source,
        int nextRetryCount,
        string errorMessage)
    {
        var headers = source?.Headers is not null
            ? new Dictionary<string, object?>(source.Headers)
            : new Dictionary<string, object?>();

        headers[RetryCountHeader] = nextRetryCount;
        headers[LastErrorHeader] = errorMessage.Length > 300 ? errorMessage[..300] : errorMessage;

        return new BasicProperties
        {
            Persistent = true,
            DeliveryMode = DeliveryModes.Persistent,
            ContentType = source?.ContentType ?? "application/json",
            MessageId = source?.MessageId,
            CorrelationId = source?.CorrelationId,
            Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            Headers = headers
        };
    }
}
