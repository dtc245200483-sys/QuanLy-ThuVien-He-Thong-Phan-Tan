using Ticket.Api.Mapping;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Microsoft.EntityFrameworkCore;

namespace Ticket.Api.Endpoints;

public static class EventEndpoints
{
    public static IEndpointRouteBuilder MapEventEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/events").WithTags("Events");

        group.MapGet("/", async (
            TicketingDbContext db,
            string? search,
            string? category,
            CancellationToken ct) =>
        {
            var query = db.Events.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var keyword = search.Trim();
                query = query.Where(e =>
                    e.Title.Contains(keyword) ||
                    e.Venue.Contains(keyword) ||
                    e.Category.Contains(keyword));
            }

            if (!string.IsNullOrWhiteSpace(category))
            {
                var cat = category.Trim();
                query = query.Where(e => e.Category == cat);
            }

            var events = await query
                .OrderBy(e => e.EventDate)
                .ToListAsync(ct);

            return Results.Ok(events.Select(e => e.ToSummaryDto()).ToList());
        })
        .WithName("GetEvents")
        .WithSummary("Tra cứu danh sách sự kiện và số vé còn lại")
        .Produces<List<EventSummaryDto>>(StatusCodes.Status200OK);

        group.MapGet("/{id:guid}", async (
            Guid id,
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var ev = await db.Events
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == id, ct);

            return ev is null
                ? Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{id}'." })
                : Results.Ok(ev.ToDetailDto());
        })
        .WithName("GetEventById")
        .WithSummary("Tra cứu chi tiết sự kiện và số vé còn lại theo ID")
        .Produces<EventDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        return app;
    }
}
