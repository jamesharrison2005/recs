using Recs.Application.Common.Interfaces;
using Recs.Domain.ValueObjects;

namespace Recs.ML.ColdStart;

/// <summary>
/// Popularity fallthrough: always works regardless of user/item interaction count.
/// Ranks by average rating score weighted by log(1 + review count) — base layer
/// for cold-start users/items.
/// </summary>
public sealed class PopularityFallthroughProvider : IRecommendationProvider
{
    private readonly IRatingRepository _ratingRepo;
    private readonly IPopularityCache? _cache;

    public PopularityFallthroughProvider(IRatingRepository ratingRepo, IPopularityCache? cache = null)
    {
        _ratingRepo = ratingRepo;
        _cache = cache;
    }

    public Task<IReadOnlyList<(string ItemId, float Score)>> GetRecommendationsAsync(
        string userId,
        int maxResults = 10,
        CancellationToken cancellationToken = default)
        => GetPopularityFallbackAsync(maxResults, cancellationToken);

    public Task<IReadOnlyList<(string ItemId, float Score)>> GetContentBasedAsync(
        string userId,
        int maxResults = 10,
        GeoLocation? origin = null,
        double? maxTravelDistanceKm = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<(string ItemId, float Score)>>(new List<(string, float)>());

    public async Task<IReadOnlyList<(string ItemId, float Score)>> GetPopularityFallbackAsync(
        int maxResults = 10,
        CancellationToken cancellationToken = default)
    {
        if (maxResults <= 0)
            return new List<(string, float)>();

        var ranked = _cache is not null
            ? await _cache.GetOrComputeAsync(ComputePopularityRankingAsync, cancellationToken)
            : await ComputePopularityRankingAsync(cancellationToken);

        return maxResults >= ranked.Count
            ? ranked
            : ranked.Take(maxResults).ToList();
    }

    private async Task<IReadOnlyList<(string ItemId, float Score)>> ComputePopularityRankingAsync(
        CancellationToken cancellationToken)
    {
        var aggregates = await _ratingRepo.GetItemRatingStatsAsync(cancellationToken);

        return aggregates
            .Select(x => (
                x.ItemId,
                Score: (float)(x.AverageScore * Math.Log(1 + x.ReviewCount))))
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.ItemId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}