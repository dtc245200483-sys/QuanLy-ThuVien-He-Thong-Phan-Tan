namespace Booking.Worker.Services;

public class WorkerOptions
{
    public const string SectionName = "Worker";

    public int MaxRetries { get; set; } = 3;
    public int RetryDelayMs { get; set; } = 1000;
    public string? HealthFilePath { get; set; }

    public string ResolveHealthFilePath() =>
        string.IsNullOrWhiteSpace(HealthFilePath)
            ? Path.Combine(Path.GetTempPath(), "booking-worker-health")
            : HealthFilePath;
}
