using System.Net;
using Recs.Domain.ValueObjects;
using Recs.Infrastructure.Weather;

namespace Recs.Tests.Infrastructure;

public class OpenMeteoWeatherServiceTests
{
    [Fact]
    public async Task GetCurrentWeatherAsync_ParsesResponse_CachesFor15Minutes_AndHandlesErrorsGracefully()
    {
        const string rainyJson = """
            {
              "latitude": 54.16,
              "longitude": -4.48,
              "current": {
                "temperature_2m": 8.4,
                "precipitation": 2.1,
                "wind_speed_10m": 44.5,
                "weather_code": 63
              }
            }
            """;

        int calls = 0;
        var handler = new StubHttpHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(rainyJson) };
        });

        var now = new DateTimeOffset(2026, 12, 17, 18, 0, 0, TimeSpan.Zero);
        using var http = new HttpClient(handler);
        using var service = new OpenMeteoWeatherService(http, new FixedTimeProvider(now));

        var first = await service.GetCurrentWeatherAsync(new GeoLocation(54.1523, -4.4861));
        var second = await service.GetCurrentWeatherAsync(new GeoLocation(54.1530, -4.4855));

        Assert.NotNull(first);
        Assert.Equal(8.4, first!.TemperatureC);
        Assert.Equal(2.1, first.PrecipitationMm);
        Assert.Equal(44.5, first.WindSpeedKmh);
        Assert.Equal("Moderate rain", first.Summary);
        Assert.True(first.IsPoorOutdoorWeather);
        Assert.False(first.IsGoodOutdoorWeather);
        Assert.Equal(1, calls); // Cached hit for nearby Douglas coords.
        Assert.Equal(first, second);

        // Offline/error path must return null gracefully instead of throwing.
        using var failingHttp = new HttpClient(new StubHttpHandler(_ => throw new HttpRequestException("Offline")));
        using var failingService = new OpenMeteoWeatherService(failingHttp, new FixedTimeProvider(now));
        var offlineResult = await failingService.GetCurrentWeatherAsync(new GeoLocation(54.1523, -4.4861));
        Assert.Null(offlineResult);
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _fn;
        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) => _fn = fn;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_fn(request));
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;
        public FixedTimeProvider(DateTimeOffset now) => _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
