using Recs.Domain.ValueObjects;

namespace Recs.Application.Common.Interfaces;

/// <summary>
/// Recommendation provider supporting content-based similarity and
/// popularity fallthrough strategies. Used both for cold-start users and
/// as the content signal in hybrid scoring.
/// </summary>
public interface IRecommendationProvider
{
    /// <summary>
    /// Get recommendations for a user using the provider's default strategy.
    /// </summary>
    Task<IReadOnlyList<(string ItemId, float Score)>> GetRecommendationsAsync(
        string userId,
        int maxResults = 10,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets recommendations using content-based similarity.
    /// Uses item features (Category, Tags, PriceTier, Location) and user preferences
    /// (PreferredCategories, PreferredPriceTiers, PreferredTags, MaxTravelDistanceKm),
    /// with optional per-request location and max travel distance overrides.
    /// </summary>
    Task<IReadOnlyList<(string ItemId, float Score)>> GetContentBasedAsync(
        string userId,
        int maxResults = 10,
        GeoLocation? origin = null,
        double? maxTravelDistanceKm = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets most popular items (weighted by average rating and review count) as a fallback.
    /// Always works regardless of user history — base layer for cold-start.
    /// </summary>
    Task<IReadOnlyList<(string ItemId, float Score)>> GetPopularityFallbackAsync(
        int maxResults = 10,
        CancellationToken cancellationToken = default);
}