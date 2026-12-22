using System.Net;
using System.Net.Http.Json;
using Ticket.Api.Messaging;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ticket.Api.Tests;

public class TicketApiFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = $"TicketTestDb_{Guid.NewGuid():N}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<TicketingDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<TicketingDbContext>>();
            services.RemoveAll<TicketingDbContext>();

            services.AddDbContext<TicketingDbContext>(options =>
                options.UseInMemoryDatabase(_dbName));
        });
    }
}

public class TicketApiTests : IClassFixture<TicketApiFactory>
{
    private readonly TicketApiFactory _factory;
    private readonly HttpClient _client;

    private static readonly Guid SampleUserId = Guid.Parse("11111111-1111-1111-1111-111111111101");
    private static readonly Guid SampleEventId = Guid.Parse("22222222-2222-2222-2222-222222222201");
    private static readonly Guid SecondEventId = Guid.Parse("22222222-2222-2222-2222-222222222202");

    public TicketApiTests(TicketApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task GetEvents_ReturnsSeededEvents_AndSupportsSearchFilter()
    {
        var events = await _client.GetFromJsonAsync<List<EventSummaryDto>>("/events");
        Assert.NotNull(events);
        Assert.Equal(5, events.Count);

        var filtered = await _client.GetFromJsonAsync<List<EventSummaryDto>>("/events?search=Acoustic");
        Assert.NotNull(filtered);
        Assert.Single(filtered);
        Assert.Equal("Đêm nhạc Acoustic Mùa Đông", filtered[0].Title);
    }

    [Fact]
    public async Task GetEventById_ReturnsDetails_And404WhenMissing()
    {
        var ev = await _client.GetFromJsonAsync<EventDetailDto>($"/events/{SampleEventId}");
        Assert.NotNull(ev);
        Assert.Equal(50, ev.TotalTickets);
        Assert.Equal(50, ev.AvailableTickets);

        var notFound = await _client.GetAsync($"/events/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
    }

    [Fact]
    public async Task GetUsers_ReturnsSeededUsers()
    {
        var users = await _client.GetFromJsonAsync<List<UserSummaryDto>>("/users");
        Assert.NotNull(users);
        Assert.Equal(3, users.Count);
    }

    [Fact]
    public async Task CreateBooking_Returns202Accepted_CreatesOutbox_AndPreventsDuplicatePending()
    {
        var invalidQty = await _client.PostAsJsonAsync("/bookings", new CreateBookingRequest(SampleEventId, SampleUserId, 0));
        Assert.Equal(HttpStatusCode.BadRequest, invalidQty.StatusCode);

        var request = new CreateBookingRequest(SampleEventId, SampleUserId, 2);
        var response = await _client.PostAsJsonAsync("/bookings", request);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.True(response.Headers.Contains("X-Correlation-Id"));

        var payload = await response.Content.ReadFromJsonAsync<CreateBookingResponse>();
        Assert.NotNull(payload);
        Assert.Equal("Pending", payload.Status);
        Assert.Equal(2, payload.Quantity);
        Assert.NotEmpty(payload.CorrelationId);

        var detail = await _client.GetFromJsonAsync<BookingDetailDto>($"/bookings/{payload.BookingId}");
        Assert.NotNull(detail);
        Assert.Equal("Pending", detail.Status);
        Assert.Equal(2, detail.Quantity);
        Assert.Equal(payload.CorrelationId, detail.CorrelationId);

        var userBookings = await _client.GetFromJsonAsync<List<BookingDetailDto>>($"/users/{SampleUserId}/bookings");
        Assert.NotNull(userBookings);
        Assert.Contains(userBookings, b => b.Id == payload.BookingId);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var outboxCount = await db.OutboxMessages.CountAsync(o => o.CorrelationId == payload.CorrelationId);
            Assert.Equal(1, outboxCount);
        }

        // Duplicate Pending booking for same user & event should return 409 Conflict
        var duplicate = await _client.PostAsJsonAsync("/bookings", request);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [Fact]
    public async Task CancelBooking_TransitionsConfirmedToCancelled_AndRestoresAvailableTickets()
    {
        var bookingId = Guid.NewGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == SecondEventId);
            ev.AvailableTickets -= 3;

            db.Bookings.Add(new Booking
            {
                Id = bookingId,
                EventId = SecondEventId,
                UserId = Guid.Parse("11111111-1111-1111-1111-111111111102"),
                Quantity = 3,
                Status = BookingStatus.Confirmed,
                CorrelationId = "test-corr-id",
                RequestedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
                ProcessedAt = DateTimeOffset.UtcNow.AddMinutes(-1)
            });
            await db.SaveChangesAsync();
        }

        var cancelRes = await _client.PostAsync($"/bookings/{bookingId}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);
        var cancelledDto = await cancelRes.Content.ReadFromJsonAsync<BookingDetailDto>();
        Assert.NotNull(cancelledDto);
        Assert.Equal("Cancelled", cancelledDto.Status);
        Assert.NotNull(cancelledDto.CancelledAt);

        // Second cancel fails with 409 Conflict
        var secondCancel = await _client.PostAsync($"/bookings/{bookingId}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, secondCancel.StatusCode);

        var updatedEvent = await _client.GetFromJsonAsync<EventDetailDto>($"/events/{SecondEventId}");
        Assert.NotNull(updatedEvent);
        Assert.Equal(updatedEvent.TotalTickets, updatedEvent.AvailableTickets);
    }

    [Fact]
    public async Task GetHealth_ReturnsOk()
    {
        var response = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

public class OutboxPublisherWorkerTests
{
    private sealed class StubPublisher(bool shouldFail) : IRabbitMqPublisher
    {
        public List<Guid> PublishedIds { get; } = [];

        public Task PublishJsonAsync(
            string exchange,
            string routingKey,
            Guid messageId,
            string correlationId,
            string jsonPayload,
            CancellationToken cancellationToken = default)
        {
            if (shouldFail)
            {
                throw new InvalidOperationException("RabbitMQ broker unreachable.");
            }

            PublishedIds.Add(messageId);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task PublishPendingBatchAsync_MarksPublished_WhenConfirmed()
    {
        var dbName = $"OutboxOk_{Guid.NewGuid():N}";
        var services = new ServiceCollection()
            .AddDbContext<TicketingDbContext>(opt => opt.UseInMemoryDatabase(dbName))
            .BuildServiceProvider();

        var messageId = Guid.NewGuid();
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = messageId,
                EventType = "BookingRequestedEvent",
                Payload = "{}",
                CorrelationId = "corr-1"
            });
            await db.SaveChangesAsync();
        }

        var publisher = new StubPublisher(shouldFail: false);
        var worker = new OutboxPublisherWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            publisher,
            NullLogger<OutboxPublisherWorker>.Instance);

        var count = await worker.PublishPendingBatchAsync(CancellationToken.None);

        Assert.Equal(1, count);
        Assert.Single(publisher.PublishedIds);

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var saved = await db.OutboxMessages.FirstAsync(m => m.Id == messageId);
            Assert.NotNull(saved.PublishedAt);
            Assert.Null(saved.LastError);
        }
    }

    [Fact]
    public async Task PublishPendingBatchAsync_RecordsRetryAndKeepsUnpublished_WhenBrokerDown()
    {
        var dbName = $"OutboxFail_{Guid.NewGuid():N}";
        var services = new ServiceCollection()
            .AddDbContext<TicketingDbContext>(opt => opt.UseInMemoryDatabase(dbName))
            .BuildServiceProvider();

        var messageId = Guid.NewGuid();
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = messageId,
                EventType = "BookingRequestedEvent",
                Payload = "{}",
                CorrelationId = "corr-2"
            });
            await db.SaveChangesAsync();
        }

        var publisher = new StubPublisher(shouldFail: true);
        var worker = new OutboxPublisherWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            publisher,
            NullLogger<OutboxPublisherWorker>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            worker.PublishPendingBatchAsync(CancellationToken.None));

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var saved = await db.OutboxMessages.FirstAsync(m => m.Id == messageId);
            Assert.Null(saved.PublishedAt);
            Assert.Equal(1, saved.RetryCount);
            Assert.Contains("unreachable", saved.LastError);
        }
    }
}
