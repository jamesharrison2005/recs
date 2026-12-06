using Recs.Application.Common.Interfaces;

namespace Recs.Application.Services;

public sealed class InMemoryPopularityCache : IPopularityCache
{
    private readonly Lock _gate = new();
    private IReadOnlyList<(string ItemId, float Score)>? _cached;

    public IReadOnlyList<(string ItemId, float Score)> GetOrCompute(
        Func<IReadOnlyList<(string ItemId, float Score)>> compute)
    {
        var snapshot = _cached;
        if (snapshot is not null)
        {
            return snapshot;
        }

        lock (_gate)
        {
            if (_cached is not null)
            {
                return _cached;
            }

            _cached = compute();
            return _cached;
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _cached = null;
        }
    }
}
