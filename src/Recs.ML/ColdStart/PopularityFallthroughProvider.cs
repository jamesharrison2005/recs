using Microsoft.EntityFrameworkCore;
using Recs.Application.Common.Interfaces;
using Recs.Infrastructure.Persistence;
using System.Collections.Generic;
using System.Linq;

namespace Recs.ML.ColdStart;

/// <summary>
/// Popularity fallthrough: always works regardless of user/item interaction count.
/// Ranks by average rating score weighted by log(1 + review count) — base layer
/// for cold-start users/items.
/// </summary>
public sealed class PopularityFallthroughProvider : IRecommendationProvider
{
    private readonly RecsDbContext _db;
    private readonly IPopularityCache? _cache;

    public PopularityFallthroughProvider(RecsDbContext db, IPopularityCache? cache = null)
    {
        _db = db;
        _cache = cache;
    }

    public IReadOnlyList<(string ItemId, float Score)> GetRecommendations(string userId, int maxResults = 10)
        => GetPopularityFallback(maxResults);

    public IReadOnlyList<(string ItemId, float Score)> GetContentBased(string userId, int maxResults = 10)
        => new List<(string, float)>();

    public IReadOnlyList<(string ItemId, float Score)> GetPopularityFallback(int maxResults = 10)
    {
        if (maxResults <= 0)
            return new List<(string, float)>();

        var ranked = _cache is not null
            ? _cache.GetOrCompute(ComputePopularityRanking)
            : ComputePopularityRanking();

        return maxResults >= ranked.Count
            ? ranked
            : ranked.Take(maxResults).ToList();
    }

    private IReadOnlyList<(string ItemId, float Score)> ComputePopularityRanking()
    {
        var aggregates = _db.Ratings
            .AsNoTracking()
            .GroupBy(r => r.ItemId)
            .Select(g => new
            {
                ItemId = g.Key,
                AvgScore = g.Average(r => (double)r.Score),
                ReviewCount = g.Count()
            })
            .ToList();

        return aggregates
            .Select(x => (
                x.ItemId,
                Score: (float)(x.AvgScore * System.Math.Log(1 + x.ReviewCount))))
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.ItemId, System.StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}