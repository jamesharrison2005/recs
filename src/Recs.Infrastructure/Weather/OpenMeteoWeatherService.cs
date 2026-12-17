using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Domain.ValueObjects;

namespace Recs.Infrastructure.Weather;

/// <summary>
/// Free, keyless live weather client backed by Open-Meteo with a 15-minute
/// in-memory cache per ~2 km grid cell and graceful offline fallback.
/// </summary>
public sealed class OpenMeteoWeatherService : IWeatherService, IDisposable
{
    private const string DefaultEndpoint = "https://api.open-meteo.com/v1/forecast";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(15);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly TimeProvider _timeProvider;
    private readonly string _endpoint;
    private readonly ConcurrentDictionary<string, WeatherSnapshot> _cache = new(StringComparer.Ordinal);

    public OpenMeteoWeatherService(
        HttpClient? httpClient = null,
        TimeProvider? timeProvider = null,
        string endpoint = DefaultEndpoint)
    {
        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        _timeProvider = timeProvider ?? TimeProvider.System;
        _endpoint = endpoint;
    }

    public async Task<WeatherSnapshot?> GetCurrentWeatherAsync(
        GeoLocation location,
        CancellationToken cancellationToken = default)
    {
        var roundedLat = Math.Round(location.Latitude * 50.0) / 50.0;
        var roundedLon = Math.Round(location.Longitude * 50.0) / 50.0;
        var cacheKey = $"{roundedLat.ToString("F2", CultureInfo.InvariantCulture)},{roundedLon.ToString("F2", CultureInfo.InvariantCulture)}";

        var now = _timeProvider.GetUtcNow();
        if (_cache.TryGetValue(cacheKey, out var cached) && now - cached.FetchedAt < CacheTtl)
        {
            return cached;
        }

        try
        {
            var url = $"{_endpoint}?latitude={roundedLat.ToString("F4", CultureInfo.InvariantCulture)}" +
                      $"&longitude={roundedLon.ToString("F4", CultureInfo.InvariantCulture)}" +
                      "&current=temperature_2m,precipitation,wind_speed_10m,weather_code";

            using var response = await _httpClient.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return cached;

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var parsed = ParseCurrentWeatherJson(json, now);
            if (parsed is not null)
            {
                _cache[cacheKey] = parsed;
                return parsed;
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Never break recommendations if Open-Meteo is unreachable or slow; return stale cache or null.
        }

        return cached;
    }

    public static WeatherSnapshot? ParseCurrentWeatherJson(string json, DateTimeOffset fetchedAt)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("current", out var current) ||
                current.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var temp = TryGetDouble(current, "temperature_2m") ?? 10.0;
            var precip = TryGetDouble(current, "precipitation") ?? 0.0;
            var wind = TryGetDouble(current, "wind_speed_10m") ?? 0.0;
            var code = TryGetInt(current, "weather_code") ?? 0;

            return new WeatherSnapshot(
                Math.Round(temp, 1),
                Math.Round(precip, 2),
                Math.Round(wind, 1),
                code,
                fetchedAt);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static double? TryGetDouble(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var v)
            ? v
            : null;

    private static int? TryGetInt(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v)
            ? v
            : null;

    public void Dispose()
    {
        if (_ownsClient)
            _httpClient.Dispose();
    }
}
