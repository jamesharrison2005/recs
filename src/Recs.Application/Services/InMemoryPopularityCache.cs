using Recs.Application.Common.Interfaces;

namespace Recs.Application.Services;

public sealed class InMemoryPopularityCache : IPopularityCache
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile IReadOnlyList<(string ItemId, float Score)>? _cached;

    public async Task<IReadOnlyList<(string ItemId, float Score)>> GetOrComputeAsync(
        Func<CancellationToken, Task<IReadOnlyList<(string ItemId, float Score)>>> compute,
        CancellationToken cancellationToken = default)
    {
        var snapshot = _cached;
        if (snapshot is not null)
        {
            return snapshot;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            snapshot = _cached;
            if (snapshot is not null)
            {
                return snapshot;
            }

            var computed = await compute(cancellationToken);
            _cached = computed;
            return computed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Invalidate()
    {
        _cached = null;
    }
}
