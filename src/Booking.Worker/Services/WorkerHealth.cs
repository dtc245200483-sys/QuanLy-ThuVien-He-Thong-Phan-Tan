using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Ticket.Shared.Data;

namespace Booking.Worker.Services;

public sealed class WorkerHealthState
{
    private volatile bool _isRabbitMqConnected;
    private string? _lastError;

    public bool IsRabbitMqConnected => _isRabbitMqConnected;
    public string? LastError => _lastError;

    public void MarkConnected()
    {
        _isRabbitMqConnected = true;
        _lastError = null;
    }

    public void MarkDisconnected(string? error)
    {
        _isRabbitMqConnected = false;
        _lastError = error;
    }
}

public sealed class WorkerHealthCheck(
    IServiceScopeFactory scopeFactory,
    WorkerHealthState healthState) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (!healthState.IsRabbitMqConnected)
        {
            return HealthCheckResult.Unhealthy(
                $"RabbitMQ consumer disconnected: {healthState.LastError ?? "waiting for connection"}.");
        }

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        var canConnectDb = await db.Database.CanConnectAsync(cancellationToken);
        if (!canConnectDb)
        {
            return HealthCheckResult.Unhealthy("SQL Server database unreachable.");
        }

        return HealthCheckResult.Healthy("Booking.Worker connected to SQL Server and RabbitMQ.");
    }
}

public sealed class HeartbeatHealthCheckPublisher(
    IOptions<WorkerOptions> options,
    ILogger<HeartbeatHealthCheckPublisher> logger) : IHealthCheckPublisher
{
    private readonly string _healthFilePath = options.Value.ResolveHealthFilePath();

    public async Task PublishAsync(HealthReport report, CancellationToken cancellationToken)
    {
        try
        {
            if (report.Status == HealthStatus.Healthy)
            {
                await File.WriteAllTextAsync(_healthFilePath, DateTimeOffset.UtcNow.ToString("O"), cancellationToken);
            }
            else if (File.Exists(_healthFilePath))
            {
                File.Delete(_healthFilePath);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to update worker health heartbeat file at {Path}.", _healthFilePath);
        }
    }
}
