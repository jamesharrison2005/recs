using Microsoft.EntityFrameworkCore;
using Recs.Application.Common.Interfaces;
using Recs.Domain.Enums;
using Recs.Infrastructure.Persistence;

namespace Recs.Api.Endpoints;

public static class HealthEndpoint
{
    public static IEndpointRouteBuilder MapHealth(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/health", async (
            RecsDbContext db,
            IRatingScorer scorer,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            try
            {
                var canConnect = await db.Database.CanConnectAsync(ct);
                if (!canConnect)
                {
                    return Results.Json(
                        new { status = "Unhealthy", database = "Unavailable" },
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                var now = timeProvider.GetUtcNow();
                var activeItems = await db.Items.CountAsync(i => i.IsActive, ct);
                var activeEventEnds = await db.Items
                    .AsNoTracking()
                    .Where(i => i.IsActive && i.Type == ItemType.Event)
                    .Select(i => i.EventEnd)
                    .ToListAsync(ct);
                var upcomingEvents = activeEventEnds.Count(end => end == null || end >= now);
                var users = await db.Users.CountAsync(ct);
                var ratings = await db.Ratings.CountAsync(ct);

                return Results.Ok(new
                {
                    status = "Healthy",
                    timestamp = now,
                    modelLoaded = scorer.IsModelLoaded,
                    catalog = new
                    {
                        activeItems,
                        upcomingEvents,
                        users,
                        ratings
                    }
                });
            }
            catch (Exception ex)
            {
                return Results.Json(
                    new { status = "Unhealthy", error = ex.Message },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
        .WithName("GetHealth");

        return routes;
    }
}
