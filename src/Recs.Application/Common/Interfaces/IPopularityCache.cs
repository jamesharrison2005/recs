namespace Recs.Application.Common.Interfaces;

/// <summary>
/// Caches precomputed popularity rankings in memory so cold-start fallback
/// avoids scanning the full ratings table on every request.
/// </summary>
public interface IPopularityCache
{
    Task<IReadOnlyList<(string ItemId, float Score)>> GetOrComputeAsync(
        Func<CancellationToken, Task<IReadOnlyList<(string ItemId, float Score)>>> compute,
        CancellationToken cancellationToken = default);

    void Invalidate();
}
