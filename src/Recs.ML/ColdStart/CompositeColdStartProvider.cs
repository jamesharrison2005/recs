using Recs.Application.Common.Interfaces;
using Recs.Domain.ValueObjects;

namespace Recs.ML.ColdStart;

/// <summary>
/// Composite cold-start provider: delegates content-based scoring to
/// <see cref="ContentBasedProvider"/> and popularity fallthrough to
/// <see cref="PopularityFallthroughProvider"/>. Registered as the single
/// <see cref="IRecommendationProvider"/> so callers get both strategies
/// without depending on concrete types.
/// </summary>
public sealed class CompositeColdStartProvider : IRecommendationProvider
{
    private readonly PopularityFallthroughProvider _popularity;
    private readonly ContentBasedProvider _contentBased;

    public CompositeColdStartProvider(PopularityFallthroughProvider popularity, ContentBasedProvider contentBased)
    {
        _popularity = popularity;
        _contentBased = contentBased;
    }

    public Task<IReadOnlyList<(string ItemId, float Score)>> GetRecommendationsAsync(
        string userId,
        int maxResults = 10,
        CancellationToken cancellationToken = default)
        => _popularity.GetPopularityFallbackAsync(maxResults, cancellationToken);

    public Task<IReadOnlyList<(string ItemId, float Score)>> GetContentBasedAsync(
        string userId,
        int maxResults = 10,
        GeoLocation? origin = null,
        double? maxTravelDistanceKm = null,
        CancellationToken cancellationToken = default)
        => _contentBased.GetContentBasedAsync(userId, maxResults, origin, maxTravelDistanceKm, cancellationToken);

    public Task<IReadOnlyList<(string ItemId, float Score)>> GetPopularityFallbackAsync(
        int maxResults = 10,
        CancellationToken cancellationToken = default)
        => _popularity.GetPopularityFallbackAsync(maxResults, cancellationToken);
}
