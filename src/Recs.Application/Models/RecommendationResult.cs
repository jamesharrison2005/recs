using Recs.Domain.Entities;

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

    public RecommendationResult(
        Item item,
        float score,
        RecommendationSource source,
        double? distanceKm = null)
    {
        Item = item;
        Score = score;
        Source = source;
        DistanceKm = distanceKm;
    }
}
