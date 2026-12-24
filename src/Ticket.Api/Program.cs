using Ticket.Api.Endpoints;
using Ticket.Api.Messaging;
using Ticket.Api.Middleware;
using Ticket.Shared.Data;
using Ticket.Shared.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (!builder.Environment.IsEnvironment("Testing") && string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Missing ConnectionStrings:DefaultConnection configuration. Set it via environment variables or appsettings.");
}

builder.Services.AddDbContext<TicketingDbContext>(options =>
    options.UseSqlServer(connectionString ?? "Server=localhost;", sqlOptions =>
        sqlOptions.EnableRetryOnFailure(
            maxRetryCount: 5,
            maxRetryDelay: TimeSpan.FromSeconds(10),
            errorNumbersToAdd: null)));

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<IRabbitMqPublisher, RabbitMqPublisher>();

if (builder.Configuration.GetValue("Outbox:Enabled", true) &&
    !builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddHostedService<OutboxPublisherWorker>();
}

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Event Ticketing API",
        Version = "v1",
        Description = "API tra cứu sự kiện và gửi yêu cầu đặt vé bất đồng bộ."
    });
});

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader());
});

var app = builder.Build();

await SeedDatabaseWithRetryAsync(app);

app.UseCors();
app.UseMiddleware<CorrelationIdMiddleware>();

if (app.Configuration.GetValue("Swagger:Enabled", true))
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Event Ticketing API v1");
    });
}

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapGet("/health", async (TicketingDbContext db, CancellationToken ct) =>
{
    var canConnect = await db.Database.CanConnectAsync(ct);
    if (!canConnect)
    {
        return Results.Json(
            new { status = "Unhealthy", database = "Disconnected" },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var pendingOutbox = await db.OutboxMessages.CountAsync(m => m.PublishedAt == null, ct);
    return Results.Ok(new
    {
        status = "Healthy",
        database = "Connected",
        pendingOutboxMessages = pendingOutbox
    });
})
.WithTags("Health")
.WithSummary("Kiểm tra tình trạng kết nối cơ sở dữ liệu và hàng đợi Outbox");

app.MapEventEndpoints();
app.MapUserEndpoints();
app.MapBookingEndpoints();

app.Run();

static async Task SeedDatabaseWithRetryAsync(WebApplication app)
{
    const int maxAttempts = 10;
    var retryDelay = TimeSpan.FromSeconds(3);

    using var scope = app.Services.CreateScope();
    var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseSeeder");
    var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

    for (var attempt = 1; attempt <= maxAttempts; attempt++)
    {
        try
        {
            await DatabaseSeeder.SeedAsync(db);
            logger.LogInformation("Database initialized and seeded successfully.");
            return;
        }
        catch (Exception ex) when (attempt < maxAttempts && !app.Environment.IsEnvironment("Testing"))
        {
            logger.LogWarning(
                ex,
                "Database seed attempt {Attempt}/{MaxAttempts} failed. Retrying in {DelaySeconds}s...",
                attempt, maxAttempts, retryDelay.TotalSeconds);
            await Task.Delay(retryDelay);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not seed database after {Attempts} attempts.", attempt);
            return;
        }
    }
}

public partial class Program;
