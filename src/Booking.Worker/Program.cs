using Booking.Worker.Services;
using Microsoft.EntityFrameworkCore;
using Ticket.Shared.Data;
using Ticket.Shared.Messaging;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Missing ConnectionStrings:DefaultConnection configuration. Set it via environment variables or appsettings.");
}

builder.Services.AddDbContext<TicketingDbContext>(options =>
    options.UseSqlServer(connectionString, sqlOptions =>
        sqlOptions.EnableRetryOnFailure(
            maxRetryCount: 5,
            maxRetryDelay: TimeSpan.FromSeconds(10),
            errorNumbersToAdd: null)));

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

builder.Services.AddSingleton<BookingProcessor>();
builder.Services.AddHostedService<BookingConsumerWorker>();

var host = builder.Build();
await host.RunAsync();
