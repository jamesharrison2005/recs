using Recs.Application.Models;
using Recs.Domain.ValueObjects;

namespace Recs.Application.Common.Interfaces;

public interface IWeatherService
{
    Task<WeatherSnapshot?> GetCurrentWeatherAsync(GeoLocation location, CancellationToken cancellationToken = default);
}
