using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Domain.Entities;

namespace Recs.Application.Services;

public sealed class PredictionService : IPredictionService
{
    private readonly IItemRepository _itemRepo;
    private readonly IRatingRepository _ratingRepo;
    private readonly IRecommendationProvider _provider;
    private readonly IRatingScorer _scorer;
    private readonly IUserRepository _userRepo;

    public PredictionService(
        IItemRepository itemRepo,
        IRatingRepository ratingRepo,
        IRecommendationProvider provider,
        IRatingScorer scorer,
        IUserRepository userRepo)
    {
        _itemRepo = itemRepo;
        _ratingRepo = ratingRepo;
        _provider = provider;
        _scorer = scorer;
        _userRepo = userRepo;
    }

    public async Task<IReadOnlyList<RecommendationResult>> PredictAsync(
        string userId,
        int n = 10,
        ItemFilter? filters = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("User ID is required.", nameof(userId));
        if (n <= 0) n = 10;

        // 2. Load context: exclude already-rated
        var rated = await _ratingRepo.GetByUserIdAsync(userId, cancellationToken);
        var seenIds = new HashSet<string>(rated.Select(r => r.ItemId), StringComparer.OrdinalIgnoreCase);

        // 3. Candidate generation: all active items, apply filter, exclude seen
        var allItems = await _itemRepo.GetAllAsync(activeOnly: true, cancellationToken);
        var candidates = allItems
            .Where(i => !seenIds.Contains(i.Id))
            .Where(i => filters == null || string.IsNullOrWhiteSpace(filters.ItemType) || MatchesType(i, filters.ItemType))
            .ToList();

        if (candidates.Count == 0)
            return new List<RecommendationResult>();

        var candidateById = candidates.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

        // Decide scoring strategy:
        // 1. User has ratings + model loaded -> collaborative (Matrix Factorization) batch scores.
        // 2. Cold start (no ratings / no model / zero scored rows): content-based if the user
        //    has preferences, otherwise popularity fallthrough.
        if (rated.Count > 0 && _scorer.IsModelLoaded)
        {
            var scores = _scorer.ScoreBatch(userId, candidates.Select(i => i.Id));
            var ranked = scores
                .Where(s => candidateById.ContainsKey(s.ItemId))
                .OrderByDescending(s => s.Score)
                .Take(n)
                .Select(s => (s.ItemId, s.Score, RecommendationSource.Collaborative))
                .ToList();

            if (ranked.Count > 0)
                return BuildResults(ranked, candidateById);
        }

        // Cold-start path
        var user = await _userRepo.GetByIdAsync(userId, cancellationToken);
        var prefs = user?.Preferences;
        var hasPrefs = prefs != null &&
            ((prefs.PreferredCategories?.Any() ?? false) ||
             (prefs.PreferredTags?.Any() ?? false) ||
             (prefs.PreferredPriceTiers?.Any() ?? false) ||
             prefs.MaxTravelDistanceKm.HasValue);

        var fallback = new List<(string ItemId, float Score, RecommendationSource Source)>();
        var selectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (hasPrefs)
        {
            var contentBased = _provider.GetContentBased(userId, Math.Max(n * 5, candidates.Count))
                .Where(p => candidateById.ContainsKey(p.ItemId))
                .OrderByDescending(p => p.Score);

            foreach (var entry in contentBased)
            {
                if (selectedIds.Add(entry.ItemId))
                {
                    fallback.Add((entry.ItemId, entry.Score, RecommendationSource.ContentBased));
                    if (fallback.Count >= n)
                        break;
                }
            }
        }

        if (fallback.Count < n)
        {
            var popularity = _provider.GetPopularityFallback(int.MaxValue)
                .Where(p => candidateById.ContainsKey(p.ItemId));

            foreach (var entry in popularity)
            {
                if (selectedIds.Add(entry.ItemId))
                {
                    fallback.Add((entry.ItemId, entry.Score, RecommendationSource.Popularity));
                    if (fallback.Count >= n)
                        break;
                }
            }
        }

        return BuildResults(fallback, candidateById);
    }

    private static IReadOnlyList<RecommendationResult> BuildResults(
        IEnumerable<(string ItemId, float Score, RecommendationSource Source)> ranked,
        IReadOnlyDictionary<string, Item> candidateById)
    {
        var results = new List<RecommendationResult>();
        foreach (var (itemId, score, source) in ranked)
        {
            if (candidateById.TryGetValue(itemId, out var item))
            {
                results.Add(new RecommendationResult(item, score, source));
            }
        }

        return results;
    }

    private static bool MatchesType(Item item, string? itemType)
    {
        if (string.IsNullOrWhiteSpace(itemType)) return true;
        // Match by enum name or category string
        var typeName = item.Type.ToString();
        return typeName.Equals(itemType, StringComparison.OrdinalIgnoreCase)
            || (item.Category?.Equals(itemType, StringComparison.OrdinalIgnoreCase) ?? false);
    }
}
