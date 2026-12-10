namespace Recs.Application.Models;

public sealed class ItemFilter
{
    public string? ItemType { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? MaxDistanceKm { get; set; }
}
