using Recs.Domain.Enums;

namespace Recs.Application.Models;

public sealed class ItemFilter
{
    public string? ItemType { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? MaxDistanceKm { get; set; }
    public TravelMode? TravelMode { get; set; }
    public int? MaxTravelMinutes { get; set; }
    public bool ThisWeekendOnly { get; set; }
    public bool IndoorOnly { get; set; }
    public bool VerifiedOnly { get; set; }
    public bool WeatherAware { get; set; }
    public int? MaxPerCategory { get; set; }
}
