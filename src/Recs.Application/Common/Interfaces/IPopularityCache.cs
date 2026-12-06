namespace Recs.Application.Common.Interfaces;

/// <summary>
/// Caches precomputed popularity rankings in memory so cold-start fallback
/// avoids scanning the full ratings table on every request.
/// </summary>
public interface IPopularityCache
{
    IReadOnlyList<(string ItemId, float Score)> GetOrCompute(
        Func<IReadOnlyList<(string ItemId, float Score)>> compute);

    void Invalidate();
}
