using System.Text;
using Booking.Worker.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using RabbitMQ.Client;
using Ticket.Shared.Data;

namespace Booking.Worker.Tests;

public class ResilienceAndHealthTests
{
    [Fact]
    public void GetRetryCount_ParsesNumericAndByteArrayHeaders()
    {
        Assert.Equal(0, DeliveryRetryHelper.GetRetryCount(null));
        Assert.Equal(0, DeliveryRetryHelper.GetRetryCount(new Dictionary<string, object?>()));

        Assert.Equal(2, DeliveryRetryHelper.GetRetryCount(new Dictionary<string, object?>
        {
            [DeliveryRetryHelper.RetryCountHeader] = 2
        }));

        Assert.Equal(3, DeliveryRetryHelper.GetRetryCount(new Dictionary<string, object?>
        {
            [DeliveryRetryHelper.RetryCountHeader] = Encoding.UTF8.GetBytes("3")
        }));
    }

    [Fact]
    public void ShouldDeadLetter_RespectsMaxRetries()
    {
        Assert.False(DeliveryRetryHelper.ShouldDeadLetter(0, maxRetries: 3));
        Assert.False(DeliveryRetryHelper.ShouldDeadLetter(2, maxRetries: 3));
        Assert.True(DeliveryRetryHelper.ShouldDeadLetter(3, maxRetries: 3));
        Assert.True(DeliveryRetryHelper.ShouldDeadLetter(4, maxRetries: 3));
    }

    [Fact]
    public void BuildRetryProperties_PreservesMetadataAndIncrementsRetryHeaders()
    {
        var original = new BasicProperties
        {
            MessageId = "msg-123",
            CorrelationId = "corr-abc",
            ContentType = "application/json",
            Headers = new Dictionary<string, object?>
            {
                [DeliveryRetryHelper.RetryCountHeader] = 1
            }
        };

        var next = DeliveryRetryHelper.BuildRetryProperties(original, nextRetryCount: 2, "Temporary DB timeout");

        Assert.Equal("msg-123", next.MessageId);
        Assert.Equal("corr-abc", next.CorrelationId);
        Assert.True(next.Persistent);
        Assert.Equal(2, next.Headers![DeliveryRetryHelper.RetryCountHeader]);
        Assert.Equal("Temporary DB timeout", next.Headers![DeliveryRetryHelper.LastErrorHeader]);
    }

    [Fact]
    public async Task WorkerHealthCheck_ReflectsRabbitMqAndDatabaseStatus()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        await using var services = new ServiceCollection()
            .AddDbContext<TicketingDbContext>(opt => opt.UseSqlite(connection))
            .BuildServiceProvider();

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            await db.Database.EnsureCreatedAsync();
        }

        var state = new WorkerHealthState();
        var check = new WorkerHealthCheck(services.GetRequiredService<IServiceScopeFactory>(), state);

        var unhealthy = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, unhealthy.Status);

        state.MarkConnected();
        var healthy = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Healthy, healthy.Status);
    }
}
