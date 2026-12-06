using Recs.Application.Models;

namespace Recs.Application.Common.Interfaces;

public interface IPredictionService
{
    /// <summary>
    /// Predict top-N recommendations for a user with optional filters.
    /// Returns item details with predicted score and recommendation source;
    /// unknown users receive popular items (with filters respected).
    /// </summary>
    Task<IReadOnlyList<RecommendationResult>> PredictAsync(
        string userId,
        int n = 10,
        ItemFilter? filters = null,
        CancellationToken cancellationToken = default);
}
