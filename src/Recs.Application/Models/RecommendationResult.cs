using Recs.Domain.Entities;
using Recs.Domain.Enums;

namespace Recs.Application.Models;

public enum RecommendationSource
{
    Collaborative,
    Hybrid,
    ContentBased,
    Popularity
}

public sealed class RecommendationResult
{
    public Item Item { get; }
    public float Score { get; }
    public RecommendationSource Source { get; }
    public double? DistanceKm { get; }
    public int? EstimatedTravelMinutes { get; }
    public TravelMode? TravelMode { get; }
    public IReadOnlyList<string> Reasons { get; }

    public RecommendationResult(
        Item item,
        float score,
        RecommendationSource source,
        double? distanceKm = null,
        int? estimatedTravelMinutes = null,
        TravelMode? travelMode = null,
        IReadOnlyList<string>? reasons = null)
    {
        Item = item;
        Score = score;
        Source = source;
        DistanceKm = distanceKm;
        EstimatedTravelMinutes = estimatedTravelMinutes;
        TravelMode = travelMode;
        Reasons = reasons ?? Array.Empty<string>();
    }
}
