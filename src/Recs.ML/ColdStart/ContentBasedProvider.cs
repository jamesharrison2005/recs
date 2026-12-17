using Recs.Application.Common.Interfaces;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;

namespace Recs.ML.ColdStart;

/// <summary>
/// Content-based recommendations using item features, explicit user preferences,
/// implicit tastes learned from the user's past ratings, location proximity,
/// and upcoming-event urgency.
/// </summary>
public sealed class ContentBasedProvider : IRecommendationProvider
{
    private readonly IUserRepository _userRepo;
    private readonly IItemRepository _itemRepo;
    private readonly IRatingRepository? _ratingRepo;
    private readonly TimeProvider _timeProvider;

    public ContentBasedProvider(
        IUserRepository userRepo,
        IItemRepository itemRepo,
        IRatingRepository? ratingRepo = null,
        TimeProvider? timeProvider = null)
    {
        _userRepo = userRepo;
        _itemRepo = itemRepo;
        _ratingRepo = ratingRepo;
        _timeProvider = timeProvider ?? TimeProvider.System;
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

        var userRatings = _ratingRepo is not null
            ? await _ratingRepo.GetByUserIdAsync(userId, cancellationToken)
            : Array.Empty<Rating>();

        var hasPreferenceSignals =
            prefs.PreferredCategories.Count > 0 ||
            prefs.PreferredTags.Count > 0 ||
            prefs.PreferredPriceTiers.Count > 0 ||
            userRatings.Count > 0 ||
            effectiveOrigin.HasValue;

        if (!hasPreferenceSignals)
            return new List<(string, float)>();

        var now = _timeProvider.GetUtcNow();
        var items = await _itemRepo.GetAllAsync(activeOnly: true, cancellationToken);
        var learnedProfile = LearnedTasteProfile.Build(userRatings, items);

        var scored = new List<(string ItemId, float Score)>(items.Count);
        foreach (var item in items)
        {
            if (item.VerificationStatus == VerificationStatus.FlaggedIssue && item.ConfidenceScore < 0.3f)
                continue;

            if (item.Type == ItemType.Event && item.EventEnd.HasValue && item.EventEnd.Value < now)
                continue;

            if (effectiveOrigin.HasValue && effectiveMaxDistance.HasValue)
            {
                var distanceKm = item.Location.DistanceToKm(effectiveOrigin.Value);
                if (distanceKm > effectiveMaxDistance.Value)
                    continue;
            }

            var score = ComputeMatchScore(item, prefs, effectiveOrigin, effectiveMaxDistance, now, learnedProfile);
            scored.Add((item.Id, score));
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.ItemId, StringComparer.OrdinalIgnoreCase)
            .Take(maxResults)
            .ToList();
    }

    /// <summary>
    /// Computes similarity score between an item and user preferences/learned tastes/location.
    /// Factors: explicit category (+1.0), tag overlap (+0.5/tag), price tier (+0.3),
    /// learned taste profile from 4-5★ likes and 1-2★ dislikes, location proximity (up to +0.5),
    /// and upcoming-event urgency boost (up to +0.35 within 14 days).
    /// </summary>
    internal static float ComputeMatchScore(
        Item item,
        UserPreferences prefs,
        GeoLocation? origin,
        double? maxTravelDistanceKm,
        DateTimeOffset? utcNow = null,
        LearnedTasteProfile? learned = null)
    {
        bool hasFeatureSignals =
            prefs.PreferredCategories.Count > 0 ||
            prefs.PreferredTags.Count > 0 ||
            prefs.PreferredPriceTiers.Count > 0 ||
            (learned is not null && learned.HasSignals);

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

        if (learned is not null && learned.HasSignals)
        {
            score += learned.ScoreItem(item);
        }

        if (score < 0f)
            score = 0f;

        // Add proximity bonus when either the item matched a preference/learned taste or the caller
        // has no feature signals (pure location proximity signal for hybrid blending).
        if (origin.HasValue && (!hasFeatureSignals || score > 0f))
        {
            double distKm = item.Location.DistanceToKm(origin.Value);
            double scaleKm = maxTravelDistanceKm is > 0 ? maxTravelDistanceKm.Value : 10.0;
            if (distKm <= scaleKm)
            {
                score += Math.Max(0f, 0.5f * (1f - (float)(distKm / scaleKm)));
            }
        }

        // Time-urgency boost for short/near-term matched events (duration <= 72h) so
        // weekend matches and gigs stand out while multi-month exhibitions don't crowd them out.
        if (item.Type == ItemType.Event && item.EventStart.HasValue && score > 0f)
        {
            var now = utcNow ?? DateTimeOffset.UtcNow;
            var duration = item.EventEnd.HasValue
                ? item.EventEnd.Value - item.EventStart.Value
                : TimeSpan.FromHours(3);

            if (duration <= TimeSpan.FromHours(72))
            {
                var untilStart = item.EventStart.Value - now;
                if (untilStart <= TimeSpan.FromHours(48) && (!item.EventEnd.HasValue || item.EventEnd.Value >= now))
                    score += 0.35f;
                else if (untilStart <= TimeSpan.FromDays(7))
                    score += 0.25f;
                else if (untilStart <= TimeSpan.FromDays(14))
                    score += 0.10f;
            }
        }

        // Weight matched scores by source/verification confidence so verified ticketed events
        // naturally outrank unverified scrapes or assumed recurring club sessions.
        if (score > 0f)
        {
            score *= 0.65f + 0.35f * Math.Clamp(item.ConfidenceScore, 0f, 1f);
        }

        return score;
    }

    public Task<IReadOnlyList<(string ItemId, float Score)>> GetPopularityFallbackAsync(
        int maxResults = 10,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<(string ItemId, float Score)>>(new List<(string, float)>());

    internal sealed class LearnedTasteProfile
    {
        private readonly Dictionary<string, float> _categoryWeights = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _tagWeights = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<PriceTier, float> _priceWeights = new();

        public bool HasSignals => _categoryWeights.Count > 0 || _tagWeights.Count > 0 || _priceWeights.Count > 0;

        public static LearnedTasteProfile Build(IReadOnlyList<Rating> ratings, IReadOnlyList<Item> catalog)
        {
            var profile = new LearnedTasteProfile();
            if (ratings.Count == 0 || catalog.Count == 0)
                return profile;

            var byId = catalog.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var rating in ratings)
            {
                if (!byId.TryGetValue(rating.ItemId, out var ratedItem))
                    continue;

                // Neutral 3★ ratings carry no directional preference signal.
                if (rating.Score >= 4.0f)
                {
                    float strength = (rating.Score - 3.0f) / 2.0f; // 4★ -> +0.5, 5★ -> +1.0
                    AddWeight(profile._categoryWeights, ratedItem.Category, strength * 0.8f);
                    foreach (var tag in ratedItem.Tags)
                        AddWeight(profile._tagWeights, tag, strength * 0.4f);
                    profile._priceWeights[ratedItem.PriceTier] =
                        profile._priceWeights.GetValueOrDefault(ratedItem.PriceTier) + strength * 0.2f;
                }
                else if (rating.Score <= 2.0f)
                {
                    float penalty = (3.0f - rating.Score) / 2.0f; // 2★ -> -0.5, 1★ -> -1.0
                    AddWeight(profile._categoryWeights, ratedItem.Category, -penalty * 0.6f);
                    foreach (var tag in ratedItem.Tags)
                        AddWeight(profile._tagWeights, tag, -penalty * 0.3f);
                }
            }

            return profile;
        }

        public float ScoreItem(Item item)
        {
            float score = 0f;

            if (_categoryWeights.TryGetValue(item.Category, out var catW))
                score += Math.Clamp(catW, -0.8f, 1.0f);

            if (item.Tags.Count > 0 && _tagWeights.Count > 0)
            {
                float tagSum = 0f;
                foreach (var tag in item.Tags)
                {
                    if (_tagWeights.TryGetValue(tag, out var tw))
                        tagSum += tw;
                }
                score += Math.Clamp(tagSum, -0.6f, 1.0f);
            }

            if (_priceWeights.TryGetValue(item.PriceTier, out var priceW) && priceW > 0f)
                score += Math.Min(priceW, 0.25f);

            return score;
        }

        private static void AddWeight(Dictionary<string, float> map, string key, float delta)
        {
            if (string.IsNullOrWhiteSpace(key))
                return;
            map[key] = map.GetValueOrDefault(key) + delta;
        }
    }
}