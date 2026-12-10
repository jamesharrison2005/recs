using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;

namespace Recs.Application.Services;

public sealed class PredictionService : IPredictionService
{
    private readonly IItemRepository _itemRepo;
    private readonly IRatingRepository _ratingRepo;
    private readonly IRecommendationProvider _provider;
    private readonly IRatingScorer _scorer;
    private readonly IUserRepository _userRepo;
    private readonly HybridScoringOptions _hybridOptions;
    private readonly TimeProvider _timeProvider;

    public PredictionService(
        IItemRepository itemRepo,
        IRatingRepository ratingRepo,
        IRecommendationProvider provider,
        IRatingScorer scorer,
        IUserRepository userRepo,
        HybridScoringOptions? hybridOptions = null,
        TimeProvider? timeProvider = null)
    {
        _itemRepo = itemRepo;
        _ratingRepo = ratingRepo;
        _provider = provider;
        _scorer = scorer;
        _userRepo = userRepo;
        _hybridOptions = hybridOptions ?? new HybridScoringOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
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

        // 1. Load user context (preferences, home location, and already-rated items)
        var user = await _userRepo.GetByIdAsync(userId, cancellationToken);
        var rated = await _ratingRepo.GetByUserIdAsync(userId, cancellationToken);
        var seenIds = new HashSet<string>(rated.Select(r => r.ItemId), StringComparer.OrdinalIgnoreCase);

        var prefs = user?.Preferences;
        GeoLocation? origin = filters is { Latitude: not null, Longitude: not null }
            ? new GeoLocation(filters.Latitude.Value, filters.Longitude.Value)
            : user?.HomeLocation;

        double? maxDistanceKm = filters?.MaxDistanceKm ?? prefs?.MaxTravelDistanceKm;

        var hasFeaturePrefs = prefs != null &&
            (prefs.PreferredCategories.Count > 0 ||
             prefs.PreferredTags.Count > 0 ||
             prefs.PreferredPriceTiers.Count > 0);

        // 2. Candidate generation: active items, exclude seen and expired events, apply type/category and travel distance filters
        var now = _timeProvider.GetUtcNow();
        var allItems = await _itemRepo.GetAllAsync(activeOnly: true, cancellationToken);
        var candidates = allItems
            .Where(i => !seenIds.Contains(i.Id))
            .Where(i => i.Type != ItemType.Event || !i.EventEnd.HasValue || i.EventEnd.Value >= now)
            .Where(i => filters == null || string.IsNullOrWhiteSpace(filters.ItemType) || MatchesType(i, filters.ItemType))
            .Where(i => !origin.HasValue || !maxDistanceKm.HasValue || i.DistanceToKm(origin.Value) <= maxDistanceKm.Value)
            .ToList();

        if (candidates.Count == 0)
            return new List<RecommendationResult>();

        var candidateById = candidates.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

        // 3. Warm-user scoring: Matrix Factorization, blended into Hybrid when content/location signals exist
        if (rated.Count > 0 && _scorer.IsModelLoaded)
        {
            var collabScores = _scorer.ScoreBatch(userId, candidates.Select(i => i.Id))
                .Where(s => candidateById.ContainsKey(s.ItemId))
                .ToList();

            if (collabScores.Count > 0)
            {
                var hasContentSignals = hasFeaturePrefs || origin.HasValue;
                if (hasContentSignals && _hybridOptions.ContentWeight > 0f)
                {
                    var contentScores = await _provider.GetContentBasedAsync(
                        userId,
                        candidates.Count,
                        origin,
                        maxDistanceKm,
                        cancellationToken);

                    var contentMap = contentScores
                        .Where(c => candidateById.ContainsKey(c.ItemId))
                        .ToDictionary(c => c.ItemId, c => c.Score, StringComparer.OrdinalIgnoreCase);

                    var maxContent = contentMap.Count > 0 ? contentMap.Values.Max() : 0f;
                    if (maxContent > 0f)
                    {
                        var totalWeight = _hybridOptions.CollaborativeWeight + _hybridOptions.ContentWeight;
                        var wCollab = totalWeight > 0f ? _hybridOptions.CollaborativeWeight / totalWeight : 0.7f;
                        var wContent = totalWeight > 0f ? _hybridOptions.ContentWeight / totalWeight : 0.3f;

                        var hybridRanked = collabScores
                            .Select(c =>
                            {
                                var rawContent = contentMap.GetValueOrDefault(c.ItemId, 0f);
                                // Scale content similarity into [1.0, 5.0] to match collaborative rating range.
                                var normalizedContent = 1.0f + 4.0f * (rawContent / maxContent);
                                var blended = Math.Clamp(wCollab * c.Score + wContent * normalizedContent, 1.0f, 5.0f);
                                return (c.ItemId, Score: blended, Source: RecommendationSource.Hybrid);
                            })
                            .OrderByDescending(x => x.Score)
                            .ThenBy(x => x.ItemId, StringComparer.OrdinalIgnoreCase)
                            .Take(n)
                            .ToList();

                        return BuildResults(hybridRanked, candidateById, origin);
                    }
                }

                var collabRanked = collabScores
                    .OrderByDescending(s => s.Score)
                    .ThenBy(s => s.ItemId, StringComparer.OrdinalIgnoreCase)
                    .Take(n)
                    .Select(s => (s.ItemId, s.Score, RecommendationSource.Collaborative))
                    .ToList();

                return BuildResults(collabRanked, candidateById, origin);
            }
        }

        // 4. Cold-start path: content-based (matching preferences) topped up with popularity
        var fallback = new List<(string ItemId, float Score, RecommendationSource Source)>();
        var selectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (hasFeaturePrefs)
        {
            var contentBased = await _provider.GetContentBasedAsync(
                userId,
                Math.Max(n * 5, candidates.Count),
                origin,
                maxDistanceKm,
                cancellationToken);

            foreach (var entry in contentBased
                .Where(p => candidateById.ContainsKey(p.ItemId) && p.Score > 0f)
                .OrderByDescending(p => p.Score)
                .ThenBy(p => p.ItemId, StringComparer.OrdinalIgnoreCase))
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
            var popularity = await _provider.GetPopularityFallbackAsync(int.MaxValue, cancellationToken);
            foreach (var entry in popularity.Where(p => candidateById.ContainsKey(p.ItemId)))
            {
                if (selectedIds.Add(entry.ItemId))
                {
                    fallback.Add((entry.ItemId, entry.Score, RecommendationSource.Popularity));
                    if (fallback.Count >= n)
                        break;
                }
            }
        }

        return BuildResults(fallback, candidateById, origin);
    }

    private static IReadOnlyList<RecommendationResult> BuildResults(
        IEnumerable<(string ItemId, float Score, RecommendationSource Source)> ranked,
        IReadOnlyDictionary<string, Item> candidateById,
        GeoLocation? origin)
    {
        var results = new List<RecommendationResult>();
        foreach (var (itemId, score, source) in ranked)
        {
            if (candidateById.TryGetValue(itemId, out var item))
            {
                double? distanceKm = origin.HasValue
                    ? Math.Round(item.DistanceToKm(origin.Value), 2)
                    : null;
                results.Add(new RecommendationResult(item, score, source, distanceKm));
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
