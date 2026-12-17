using Recs.Api.Contracts;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Domain.Enums;

namespace Recs.Api.Endpoints;

public static class RecommendationsEndpoint
{
    public static IEndpointRouteBuilder MapRecommendations(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/recommendations/{userId}", async (
            string userId,
            int? n,
            string? itemType,
            double? lat,
            double? lon,
            double? maxDistanceKm,
            string? travelMode,
            int? maxTravelMinutes,
            bool? thisWeekendOnly,
            bool? indoorOnly,
            bool? verifiedOnly,
            bool? weatherAware,
            IPredictionService service,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(userId))
                return Results.BadRequest(new { error = "userId is required." });

            if (n is <= 0 or > 100)
                return Results.BadRequest(new { error = "n must be between 1 and 100." });

            if (lat.HasValue != lon.HasValue)
                return Results.BadRequest(new { error = "lat and lon must both be provided together." });

            if (lat.HasValue && (double.IsNaN(lat.Value) || double.IsInfinity(lat.Value) || lat.Value is < -90.0 or > 90.0))
                return Results.BadRequest(new { error = "lat must be between -90 and 90." });

            if (lon.HasValue && (double.IsNaN(lon.Value) || double.IsInfinity(lon.Value) || lon.Value is < -180.0 or > 180.0))
                return Results.BadRequest(new { error = "lon must be between -180 and 180." });

            if (maxDistanceKm.HasValue && (double.IsNaN(maxDistanceKm.Value) || double.IsInfinity(maxDistanceKm.Value) || maxDistanceKm.Value <= 0))
                return Results.BadRequest(new { error = "maxDistanceKm must be greater than 0." });

            if (maxTravelMinutes is <= 0)
                return Results.BadRequest(new { error = "maxTravelMinutes must be greater than 0." });

            TravelMode? parsedMode = null;
            if (!string.IsNullOrWhiteSpace(travelMode))
            {
                if (!Enum.TryParse<TravelMode>(travelMode.Trim(), ignoreCase: true, out var modeValue))
                {
                    return Results.BadRequest(new
                    {
                        error = $"Invalid travelMode '{travelMode}'. Valid values: {string.Join(", ", Enum.GetNames<TravelMode>())}."
                    });
                }
                parsedMode = modeValue;
            }

            var filters = new ItemFilter
            {
                ItemType = itemType,
                Latitude = lat,
                Longitude = lon,
                MaxDistanceKm = maxDistanceKm,
                TravelMode = parsedMode,
                MaxTravelMinutes = maxTravelMinutes,
                ThisWeekendOnly = thisWeekendOnly == true,
                IndoorOnly = indoorOnly == true,
                VerifiedOnly = verifiedOnly == true,
                WeatherAware = weatherAware == true
            };

            var results = await service.PredictAsync(userId, n ?? 10, filters, ct);
            var response = results.Select(RecommendationResponse.FromResult).ToList();
            return Results.Ok(response);
        })
        .WithName("GetRecommendations");

        return routes;
    }
}
