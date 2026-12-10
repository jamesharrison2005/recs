using Recs.Application.Common.Interfaces;
using Recs.Domain.Entities;
using Recs.Domain.ValueObjects;

namespace Recs.ML.ColdStart;

/// <summary>
/// Content-based recommendations using item features + user preferences and location feasibility.
/// Used both for cold-start users and as the content similarity signal in hybrid scoring.
/// </summary>
public sealed class ContentBasedProvider : IRecommendationProvider
{
    private readonly IUserRepository _userRepo;
    private readonly IItemRepository _itemRepo;

    public ContentBasedProvider(IUserRepository userRepo, IItemRepository itemRepo)
    {
        _userRepo = userRepo;
        _itemRepo = itemRepo;
    }

    public Task<IReadOnlyList<(string ItemId, float Score)>> GetRecommendationsAsync(
        string userId,
        int maxResults = 10,
        CancellationToken cancellationToken = default)
        => GetContentBasedAsync(userId, maxResults, cancellationToken: cancellationToken);

    public async Task<IReadOnlyList<(string ItemId, float Score)>> GetContentBasedAsync(
        string userId,
        int maxResults = 10,
        GeoLocation? origin = null,
        double? maxTravelDistanceKm = null,
        CancellationToken cancellationToken = default)
    {
        if (maxResults <= 0)
            return new List<(string, float)>();

        var user = await _userRepo.GetByIdAsync(userId, cancellationToken);
        var prefs = user?.Preferences ?? UserPreferences.Empty;
        var effectiveOrigin = origin ?? user?.HomeLocation;
        var effectiveMaxDistance = maxTravelDistanceKm ?? prefs.MaxTravelDistanceKm;

        var hasPreferenceSignals =
            prefs.PreferredCategories.Count > 0 ||
            prefs.PreferredTags.Count > 0 ||
            prefs.PreferredPriceTiers.Count > 0 ||
            effectiveOrigin.HasValue;

        if (!hasPreferenceSignals)
            return new List<(string, float)>();

        var items = await _itemRepo.GetAllAsync(activeOnly: true, cancellationToken);

        var scored = new List<(string ItemId, float Score)>(items.Count);
        foreach (var item in items)
        {
            if (effectiveOrigin.HasValue && effectiveMaxDistance.HasValue)
            {
                var distanceKm = item.Location.DistanceToKm(effectiveOrigin.Value);
                if (distanceKm > effectiveMaxDistance.Value)
                    continue;
            }

            var score = ComputeMatchScore(item, prefs, effectiveOrigin, effectiveMaxDistance);
            scored.Add((item.Id, score));
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.ItemId, StringComparer.OrdinalIgnoreCase)
            .Take(maxResults)
            .ToList();
    }

    /// <summary>
    /// Computes similarity score between an item and user preferences/location.
    /// Factors: category match (+1.0), tag overlap (+0.5 per tag), price tier match (+0.3),
    /// and location proximity (up to +0.5 scaling down to 0 at max distance or 10 km).
    /// </summary>
    internal static float ComputeMatchScore(
        Item item,
        UserPreferences prefs,
        GeoLocation? origin,
        double? maxTravelDistanceKm)
    {
        bool hasFeaturePreferences =
            prefs.PreferredCategories.Count > 0 ||
            prefs.PreferredTags.Count > 0 ||
            prefs.PreferredPriceTiers.Count > 0;

        float score = 0f;

        if (prefs.PreferredCategories.Count > 0 &&
            prefs.PreferredCategories.Contains(item.Category))
        {
            score += 1.0f;
        }

        if (prefs.PreferredTags.Count > 0 && item.Tags.Count > 0)
        {
            int overlap = item.Tags.Count(t => prefs.PreferredTags.Contains(t));
            score += overlap * 0.5f;
        }

        if (prefs.PreferredPriceTiers.Count > 0 &&
            prefs.PreferredPriceTiers.Contains(item.PriceTier))
        {
            score += 0.3f;
        }

        // Add proximity bonus when either the item matched a preference or the caller
        // has no feature preferences (pure location proximity signal for hybrid blending).
        if (origin.HasValue && (!hasFeaturePreferences || score > 0f))
        {
            double distKm = item.Location.DistanceToKm(origin.Value);
            double scaleKm = maxTravelDistanceKm is > 0 ? maxTravelDistanceKm.Value : 10.0;
            if (distKm <= scaleKm)
            {
                score += Math.Max(0f, 0.5f * (1f - (float)(distKm / scaleKm)));
            }
        }

        return score;
    }

    public Task<IReadOnlyList<(string ItemId, float Score)>> GetPopularityFallbackAsync(
        int maxResults = 10,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<(string ItemId, float Score)>>(new List<(string, float)>());
}