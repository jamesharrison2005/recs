using Recs.Application.Common.Interfaces;
using Recs.Domain.ValueObjects;

namespace Recs.Api.Endpoints;

public static class WeatherEndpoint
{
    private const double DefaultDouglasLat = 54.1523;
    private const double DefaultDouglasLon = -4.4861;

    public static IEndpointRouteBuilder MapWeather(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/weather", async (
            double? lat,
            double? lon,
            IWeatherService weatherService,
            CancellationToken ct) =>
        {
            if (lat.HasValue != lon.HasValue)
                return Results.BadRequest(new { error = "lat and lon must both be provided together." });

            var effectiveLat = lat ?? DefaultDouglasLat;
            var effectiveLon = lon ?? DefaultDouglasLon;

            if (double.IsNaN(effectiveLat) || double.IsInfinity(effectiveLat) || effectiveLat is < -90.0 or > 90.0)
                return Results.BadRequest(new { error = "lat must be between -90 and 90." });

            if (double.IsNaN(effectiveLon) || double.IsInfinity(effectiveLon) || effectiveLon is < -180.0 or > 180.0)
                return Results.BadRequest(new { error = "lon must be between -180 and 180." });

            var snapshot = await weatherService.GetCurrentWeatherAsync(new GeoLocation(effectiveLat, effectiveLon), ct);
            if (snapshot is null)
            {
                return Results.Ok(new
                {
                    available = false,
                    message = "Live weather temporarily unavailable."
                });
            }

            var mode = snapshot.IsPoorOutdoorWeather
                ? "IndoorBoost"
                : snapshot.IsGoodOutdoorWeather
                    ? "OutdoorBoost"
                    : "Neutral";

            return Results.Ok(new
            {
                available = true,
                temperatureC = snapshot.TemperatureC,
                precipitationMm = snapshot.PrecipitationMm,
                windSpeedKmh = snapshot.WindSpeedKmh,
                weatherCode = snapshot.WeatherCode,
                summary = snapshot.Summary,
                icon = snapshot.Icon,
                isPoorOutdoorWeather = snapshot.IsPoorOutdoorWeather,
                isGoodOutdoorWeather = snapshot.IsGoodOutdoorWeather,
                recommendationMode = mode,
                fetchedAt = snapshot.FetchedAt
            });
        })
        .WithName("GetCurrentWeather");

        return routes;
    }
}
