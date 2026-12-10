using Recs.Domain.Entities;
using Recs.Domain.Enums;

namespace Recs.Domain.ValueObjects;

/// <summary>
/// Estimates Isle of Man travel distance and time for walking, driving, or Bus Vannin,
/// and evaluates whether a user can realistically reach an upcoming event in time.
/// </summary>
public readonly record struct TravelEstimate(
    TravelMode Mode,
    double StraightLineKm,
    double EstimatedRouteKm,
    int EstimatedMinutes)
{
    public static TravelEstimate Estimate(GeoLocation origin, GeoLocation destination, TravelMode mode)
    {
        double straightKm = origin.DistanceToKm(destination);
        if (straightKm <= 0.05)
        {
            return new TravelEstimate(mode, Math.Round(straightKm, 2), Math.Round(straightKm, 2), 0);
        }

        (double tortuosity, double speedKmh, double overheadMinutes) = mode switch
        {
            TravelMode.Walk => (1.25, 4.8, 0.0),
            TravelMode.Bus => (1.35, 28.0, 10.0),
            _ => (1.30, 45.0, 3.0) // Drive
        };

        double routeKm = straightKm * tortuosity;
        double minutes = (routeKm / speedKmh) * 60.0 + overheadMinutes;

        return new TravelEstimate(
            mode,
            Math.Round(straightKm, 2),
            Math.Round(routeKm, 2),
            Math.Max(1, (int)Math.Ceiling(minutes)));
    }

    /// <summary>
    /// Returns true if the user can arrive before the event ends (with at least 15 minutes
    /// remaining for events longer than 30 minutes) or within 30 minutes of start when no end time is set.
    /// </summary>
    public static bool CanReachEvent(Item item, TravelEstimate travel, DateTimeOffset utcNow)
    {
        if (item.Type != ItemType.Event)
            return true;

        var arrival = utcNow.AddMinutes(travel.EstimatedMinutes);

        if (item.EventEnd.HasValue)
        {
            var duration = item.EventStart.HasValue
                ? item.EventEnd.Value - item.EventStart.Value
                : TimeSpan.FromHours(1);

            var cutoff = duration > TimeSpan.FromMinutes(30)
                ? item.EventEnd.Value.AddMinutes(-15)
                : item.EventEnd.Value;

            return arrival <= cutoff;
        }

        if (item.EventStart.HasValue)
        {
            return arrival <= item.EventStart.Value.AddMinutes(30);
        }

        return true;
    }
}
