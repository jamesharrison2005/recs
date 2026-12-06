using Recs.Api.Contracts;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;

namespace Recs.Api.Endpoints;

public static class RecommendationsEndpoint
{
    public static IEndpointRouteBuilder MapRecommendations(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/recommendations/{userId}", async (
            string userId,
            int? n,
            string? itemType,
            IPredictionService service,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(userId))
                return Results.BadRequest(new { error = "userId is required." });

            if (n is <= 0 or > 100)
                return Results.BadRequest(new { error = "n must be between 1 and 100." });

            var filters = new ItemFilter { ItemType = itemType };
            var results = await service.PredictAsync(userId, n ?? 10, filters, ct);
            var response = results.Select(RecommendationResponse.FromResult).ToList();
            return Results.Ok(response);
        })
        .WithName("GetRecommendations");

        return routes;
    }
}
