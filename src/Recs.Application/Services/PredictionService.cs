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
    private readonly IWeatherService? _weatherService;

    public PredictionService(
        IItemRepository itemRepo,
        IRatingRepository ratingRepo,
        IRecommendationProvider provider,
        IRatingScorer scorer,
        IUserRepository userRepo,
        HybridScoringOptions? hybridOptions = null,
        TimeProvider? timeProvider = null,
        IWeatherService? weatherService = null)
    {
        _itemRepo = itemRepo;
        _ratingRepo = ratingRepo;
        _provider = provider;
        _scorer = scorer;
        _userRepo = userRepo;
        _hybridOptions = hybridOptions ?? new HybridScoringOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _weatherService = weatherService;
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
        var travelMode = filters?.TravelMode ?? TravelMode.Drive;
        int? maxTravelMinutes = filters?.MaxTravelMinutes;
        bool thisWeekendOnly = filters?.ThisWeekendOnly == true;
        bool indoorOnly = filters?.IndoorOnly == true;
        bool verifiedOnly = filters?.VerifiedOnly == true;
        bool weatherAware = filters?.WeatherAware == true;
        WeatherSnapshot? weather = weatherAware && _weatherService is not null
            ? await _weatherService.GetCurrentWeatherAsync(origin ?? new GeoLocation(54.1523, -4.4861), cancellationToken)
            : null;
        int? effectiveCategoryCap = filters?.MaxPerCategory
            ?? (string.IsNullOrWhiteSpace(filters?.ItemType) && n >= 6
                ? Math.Max(3, (int)Math.Ceiling(n / 3.0))
                : null);

        var hasFeaturePrefs = prefs != null &&
            (prefs.PreferredCategories.Count > 0 ||
             prefs.PreferredTags.Count > 0 ||
             prefs.PreferredPriceTiers.Count > 0);

        // 2. Candidate generation: active items, exclude seen, expired/unreachable events, apply filters
        var now = _timeProvider.GetUtcNow();
        var weekendEnd = GetUpcomingWeekendEndUtc(now);
        var allItems = await _itemRepo.GetAllAsync(activeOnly: true, cancellationToken);
        var travelByItemId = new Dictionary<string, TravelEstimate>(StringComparer.OrdinalIgnoreCase);

        var filtered = new List<Item>(allItems.Count);
        foreach (var item in allItems)
        {
            if (seenIds.Contains(item.Id))
                continue;

            if (item.VerificationStatus == VerificationStatus.FlaggedIssue && item.ConfidenceScore < 0.3f)
                continue;

            if (verifiedOnly && !IsVerifiedEnough(item))
                continue;

            if (item.Type == ItemType.Event && item.EventEnd.HasValue && item.EventEnd.Value < now)
                continue;

            if (thisWeekendOnly)
            {
                if (item.Type != ItemType.Event || !item.EventStart.HasValue)
                    continue;

                var evEnd = item.EventEnd ?? item.EventStart.Value;
                if (item.EventStart.Value > weekendEnd || evEnd < now)
                    continue;

                // Exclude long-running multi-week exhibitions that started before this week
                // so "This Weekend" highlights actual weekend fixtures and shows.
                var duration = evEnd - item.EventStart.Value;
                if (duration > TimeSpan.FromDays(14) && item.EventStart.Value < now.AddDays(-1))
                    continue;
            }

            if (filters != null && !string.IsNullOrWhiteSpace(filters.ItemType) && !MatchesType(item, filters.ItemType))
                continue;

            if (indoorOnly && !IsIndoorFriendly(item))
                continue;

            if (origin.HasValue)
            {
                var estimate = TravelEstimate.Estimate(origin.Value, item.Location, travelMode);
                if (maxDistanceKm.HasValue && estimate.StraightLineKm > maxDistanceKm.Value)
                    continue;

                if (maxTravelMinutes.HasValue && estimate.EstimatedMinutes > maxTravelMinutes.Value)
                    continue;

                if (!TravelEstimate.CanReachEvent(item, estimate, now))
                    continue;

                travelByItemId[item.Id] = estimate;
            }

            filtered.Add(item);
        }

        // Collapse recurring event series (same event name across multiple future dates)
        // to their earliest upcoming occurrence so one weekly event doesn't dominate top-N.
        var candidates = DeduplicateRecurringEvents(filtered);

        if (candidates.Count == 0)
            return new List<RecommendationResult>();

        var candidateById = candidates.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
        var likedItems = BuildLikedItems(rated, allItems);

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

                        var hybridOrdered = collabScores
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
                            .ToList();

                        var hybridWeighted = ApplyWeatherAdjustment(hybridOrdered, candidateById, weather);
                        var hybridRanked = ApplyCategoryDiversity(hybridWeighted, candidateById, n, effectiveCategoryCap);
                        return BuildResults(hybridRanked, candidateById, travelByItemId, prefs, likedItems, now, weather);
                    }
                }

                var collabOrdered = collabScores
                    .OrderByDescending(s => s.Score)
                    .ThenBy(s => s.ItemId, StringComparer.OrdinalIgnoreCase)
                    .Select(s => (s.ItemId, s.Score, RecommendationSource.Collaborative))
                    .ToList();

                var collabWeighted = ApplyWeatherAdjustment(collabOrdered, candidateById, weather);
                var collabRanked = ApplyCategoryDiversity(collabWeighted, candidateById, n, effectiveCategoryCap);
                return BuildResults(collabRanked, candidateById, travelByItemId, prefs, likedItems, now, weather);
            }
        }

        // 4. Cold-start / early-data path: content-based (explicit prefs + learned rating tastes) topped up with popularity
        var fallbackPool = new List<(string ItemId, float Score, RecommendationSource Source)>();
        var selectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var poolLimit = effectiveCategoryCap.HasValue || weather is not null ? Math.Max(n * 4, 48) : n;

        if (hasFeaturePrefs || rated.Count > 0)
        {
            var contentBased = await _provider.GetContentBasedAsync(
                userId,
                Math.Max(poolLimit, candidates.Count),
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
                    fallbackPool.Add((entry.ItemId, entry.Score, RecommendationSource.ContentBased));
                    if (fallbackPool.Count >= poolLimit)
                        break;
                }
            }
        }

        if (fallbackPool.Count < poolLimit)
        {
            var popularity = await _provider.GetPopularityFallbackAsync(int.MaxValue, cancellationToken);
            foreach (var entry in popularity.Where(p => candidateById.ContainsKey(p.ItemId)))
            {
                if (selectedIds.Add(entry.ItemId))
                {
                    fallbackPool.Add((entry.ItemId, entry.Score, RecommendationSource.Popularity));
                    if (fallbackPool.Count >= poolLimit)
                        break;
                }
            }
        }

        var weatherAdjusted = ApplyWeatherAdjustment(fallbackPool, candidateById, weather);
        var fallback = ApplyCategoryDiversity(weatherAdjusted, candidateById, n, effectiveCategoryCap);
        return BuildResults(fallback, candidateById, travelByItemId, prefs, likedItems, now, weather);
    }

    private static IReadOnlyList<RecommendationResult> BuildResults(
        IEnumerable<(string ItemId, float Score, RecommendationSource Source)> ranked,
        IReadOnlyDictionary<string, Item> candidateById,
        IReadOnlyDictionary<string, TravelEstimate> travelByItemId,
        UserPreferences? prefs,
        IReadOnlyList<(Item Item, float RatingScore)> likedItems,
        DateTimeOffset now,
        WeatherSnapshot? weather = null)
    {
        var results = new List<RecommendationResult>();
        foreach (var (itemId, score, source) in ranked)
        {
            if (candidateById.TryGetValue(itemId, out var item))
            {
                travelByItemId.TryGetValue(itemId, out var travel);
                bool hasTravel = travelByItemId.ContainsKey(itemId);
                var reasons = BuildReasons(item, source, hasTravel ? travel : null, prefs, likedItems, now, weather);

                if (hasTravel)
                {
                    results.Add(new RecommendationResult(
                        item,
                        score,
                        source,
                        travel.StraightLineKm,
                        travel.EstimatedMinutes,
                        travel.Mode,
                        reasons));
                }
                else
                {
                    results.Add(new RecommendationResult(item, score, source, reasons: reasons));
                }
            }
        }

        return results;
    }

    private static IReadOnlyList<(Item Item, float RatingScore)> BuildLikedItems(
        IReadOnlyList<Rating> rated,
        IReadOnlyList<Item> allItems)
    {
        if (rated.Count == 0)
            return Array.Empty<(Item, float)>();

        var byId = allItems.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
        return rated
            .Where(r => r.Score >= 4.0f && byId.ContainsKey(r.ItemId))
            .OrderByDescending(r => r.Score)
            .ThenByDescending(r => r.Timestamp)
            .Select(r => (byId[r.ItemId], r.Score))
            .ToList();
    }

    private static IReadOnlyList<string> BuildReasons(
        Item item,
        RecommendationSource source,
        TravelEstimate? travel,
        UserPreferences? prefs,
        IReadOnlyList<(Item Item, float RatingScore)> likedItems,
        DateTimeOffset now,
        WeatherSnapshot? weather = null)
    {
        var reasons = new List<string>(4);

        if (source == RecommendationSource.Hybrid)
            reasons.Add("Blends your rating patterns with your preferences");
        else if (source == RecommendationSource.Collaborative)
            reasons.Add("Matches your past rating patterns");
        else if (source == RecommendationSource.Popularity)
            reasons.Add("Popular choice on the island");

        if (prefs is not null)
        {
            if (prefs.PreferredCategories.Contains(item.Category))
                reasons.Add($"Matches your {item.Category} preference");

            var matchedTags = item.Tags
                .Where(t => prefs.PreferredTags.Contains(t))
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .Take(2)
                .ToList();
            if (matchedTags.Count > 0)
                reasons.Add($"Matches tags: {string.Join(", ", matchedTags)}");

            if (prefs.PreferredPriceTiers.Contains(item.PriceTier))
                reasons.Add($"Fits your {item.PriceTier} budget");
        }

        if (likedItems.Count > 0)
        {
            var similar = likedItems.FirstOrDefault(l =>
                l.Item.Category.Equals(item.Category, StringComparison.OrdinalIgnoreCase) ||
                l.Item.Tags.Any(t => item.Tags.Contains(t)));

            if (similar.Item is not null)
                reasons.Add($"Similar to {similar.Item.Name} ({similar.RatingScore:0.#}★)");
        }

        if (item.Type == ItemType.Event && item.EventStart.HasValue)
        {
            var duration = item.EventEnd.HasValue
                ? item.EventEnd.Value - item.EventStart.Value
                : TimeSpan.FromHours(3);

            if (duration <= TimeSpan.FromHours(72))
            {
                var untilStart = item.EventStart.Value - now;
                if (untilStart <= TimeSpan.FromHours(48))
                    reasons.Add("Happening within 48 hours");
                else if (untilStart <= TimeSpan.FromDays(7))
                    reasons.Add("Coming up this week");
            }
        }

        if (item.VerificationStatus == VerificationStatus.ConfirmedTicketed)
            reasons.Add("Verified ticketed listing");
        else if (item.VerificationStatus == VerificationStatus.VerifiedOrganiser)
            reasons.Add("Confirmed by organiser / locals");
        else if (item.VerificationStatus == VerificationStatus.ScheduledRecurring)
            reasons.Add("Recurring session — check Facebook/organiser");

        if (weather is not null)
        {
            if (weather.IsPoorOutdoorWeather && IsIndoorFriendly(item))
                reasons.Add($"{weather.Icon} Indoor pick for {weather.Summary.ToLowerInvariant()} ({weather.TemperatureC:0}°C)");
            else if (weather.IsGoodOutdoorWeather && !IsIndoorFriendly(item))
                reasons.Add($"{weather.Icon} Great outdoor weather ({weather.TemperatureC:0}°C, {weather.Summary.ToLowerInvariant()})");
        }

        if (travel.HasValue)
        {
            reasons.Add($"~{travel.Value.EstimatedMinutes} min {travel.Value.Mode.ToString().ToLowerInvariant()} ({travel.Value.StraightLineKm} km)");
        }

        return reasons.Take(4).ToList();
    }

    private static DateTimeOffset GetUpcomingWeekendEndUtc(DateTimeOffset now)
    {
        int daysUntilSunday = ((int)DayOfWeek.Sunday - (int)now.DayOfWeek + 7) % 7;
        var sunday = now.UtcDateTime.Date.AddDays(daysUntilSunday);
        return new DateTimeOffset(sunday.Year, sunday.Month, sunday.Day, 23, 59, 59, TimeSpan.Zero);
    }

    private static readonly HashSet<string> SportCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "Sports", "Cycling", "Watersports", "Climbing", "Golf", "Swimming", "Sports & Fitness"
    };

    private static readonly HashSet<string> OutdoorDefaultCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "Outdoor & Walking", "Cycling", "Watersports", "Golf", "Market"
    };

    private static bool MatchesType(Item item, string? itemType)
    {
        if (string.IsNullOrWhiteSpace(itemType)) return true;
        var filter = itemType.Trim();

        // Match by enum name or exact category string.
        if (item.Type.ToString().Equals(filter, StringComparison.OrdinalIgnoreCase) ||
            (item.Category?.Equals(filter, StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return true;
        }

        // "Sports" acts as a parent umbrella covering Cycling, Watersports, Climbing, Golf, Swimming, and Sports & Fitness.
        if (filter.Equals("Sports", StringComparison.OrdinalIgnoreCase) &&
            ((item.Category is not null && SportCategories.Contains(item.Category)) || item.Tags.Contains("sports")))
        {
            return true;
        }

        // For non-enum filters (e.g. tag queries), allow exact tag match as fallback.
        if (!Enum.TryParse<ItemType>(filter, ignoreCase: true, out _) && item.Tags.Contains(filter))
        {
            return true;
        }

        return false;
    }

    public static bool IsVerifiedEnough(Item item) =>
        item.VerificationStatus is VerificationStatus.OfficialListing
            or VerificationStatus.ConfirmedTicketed
            or VerificationStatus.VerifiedOrganiser;

    internal static bool IsIndoorFriendly(Item item)
    {
        if (item.Tags.Contains("indoor"))
            return true;

        if (item.Tags.Contains("outdoor"))
            return false;

        if (item.Type == ItemType.Restaurant)
            return true;

        if (!string.IsNullOrWhiteSpace(item.Category) && OutdoorDefaultCategories.Contains(item.Category))
            return false;

        return true;
    }

    private static List<(string ItemId, float Score, RecommendationSource Source)> ApplyWeatherAdjustment(
        List<(string ItemId, float Score, RecommendationSource Source)> ordered,
        IReadOnlyDictionary<string, Item> candidateById,
        WeatherSnapshot? weather)
    {
        if (weather is null || (!weather.IsPoorOutdoorWeather && !weather.IsGoodOutdoorWeather))
            return ordered;

        return ordered
            .Select(entry =>
            {
                if (!candidateById.TryGetValue(entry.ItemId, out var item))
                    return entry;

                var isIndoor = IsIndoorFriendly(item);
                float multiplier = 1.0f;
                if (weather.IsPoorOutdoorWeather)
                    multiplier = isIndoor ? 1.20f : 0.80f;
                else if (weather.IsGoodOutdoorWeather && !isIndoor)
                    multiplier = 1.08f;

                return (entry.ItemId, Score: entry.Score * multiplier, entry.Source);
            })
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.ItemId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<(string ItemId, float Score, RecommendationSource Source)> ApplyCategoryDiversity(
        List<(string ItemId, float Score, RecommendationSource Source)> ordered,
        IReadOnlyDictionary<string, Item> candidateById,
        int n,
        int? maxPerCategory)
    {
        if (!maxPerCategory.HasValue || maxPerCategory.Value <= 0 || ordered.Count <= n)
            return ordered.Take(n).ToList();

        var cap = maxPerCategory.Value;
        var selected = new List<(string ItemId, float Score, RecommendationSource Source)>(n);
        var deferred = new List<(string ItemId, float Score, RecommendationSource Source)>();
        var categoryCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in ordered)
        {
            var category = candidateById.TryGetValue(entry.ItemId, out var item)
                ? item.Category
                : string.Empty;

            var count = categoryCounts.GetValueOrDefault(category);
            if (count < cap)
            {
                selected.Add(entry);
                categoryCounts[category] = count + 1;
                if (selected.Count >= n)
                    break;
            }
            else
            {
                deferred.Add(entry);
            }
        }

        if (selected.Count < n)
        {
            foreach (var entry in deferred)
            {
                selected.Add(entry);
                if (selected.Count >= n)
                    break;
            }
        }

        return selected;
    }

    private static List<Item> DeduplicateRecurringEvents(List<Item> items)
    {
        var result = new List<Item>(items.Count);
        var earliestEventByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            if (item.Type != ItemType.Event)
            {
                result.Add(item);
                continue;
            }

            var key = item.Name.Trim();
            if (!earliestEventByName.TryGetValue(key, out var existingIndex))
            {
                earliestEventByName[key] = result.Count;
                result.Add(item);
                continue;
            }

            var existing = result[existingIndex];
            var candidateStart = item.EventStart ?? DateTimeOffset.MaxValue;
            var existingStart = existing.EventStart ?? DateTimeOffset.MaxValue;
            if (candidateStart < existingStart)
            {
                result[existingIndex] = item;
            }
        }

        return result;
    }
}
