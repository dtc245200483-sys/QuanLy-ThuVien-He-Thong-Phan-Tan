using System.Net;
using System.Net.Http.Json;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
}
