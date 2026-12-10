using Microsoft.ML;
using Recs.Application.Common.Interfaces;
using Recs.ML.Models;

namespace Recs.ML;

public sealed class RatingScorer : IRatingScorer, IDisposable
{
    private readonly ITransformer? _model;
    private readonly Lock _engineCreationLock = new();
    private readonly ThreadLocal<PredictionEngine<RatingData, Prediction>>? _engines;
    private bool _disposed;

    public bool IsModelLoaded => _model != null;

    public RatingScorer(string? modelPath = null)
    {
        if (!string.IsNullOrWhiteSpace(modelPath) && File.Exists(modelPath))
        {
            var loaderContext = new MLContext();
            _model = loaderContext.Model.Load(modelPath, out _);
            _engines = new ThreadLocal<PredictionEngine<RatingData, Prediction>>(
                CreateEngine,
                trackAllValues: true);
        }
    }

    public RatingScorer(ITransformer model)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _engines = new ThreadLocal<PredictionEngine<RatingData, Prediction>>(
            CreateEngine,
            trackAllValues: true);
    }

    public IReadOnlyList<(string ItemId, float Score)> ScoreBatch(string userId, IEnumerable<string> itemIds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var candidates = itemIds.ToList();
        if (candidates.Count == 0 || _engines == null)
            return new List<(string, float)>();

        var engine = _engines.Value!;
        var input = new RatingData { UserId = userId, Score = 0f };
        var result = new List<(string ItemId, float Score)>(candidates.Count);

        foreach (var id in candidates)
        {
            input.ItemId = id;
            var score = engine.Predict(input).Score;
            if (!float.IsNaN(score) && !float.IsInfinity(score))
            {
                result.Add((id, Math.Clamp(score, 1.0f, 5.0f)));
            }
        }

        return result;
    }

    private PredictionEngine<RatingData, Prediction> CreateEngine()
    {
        lock (_engineCreationLock)
        {
            var threadContext = new MLContext();
            return threadContext.Model.CreatePredictionEngine<RatingData, Prediction>(_model!);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_engines is not null)
        {
            foreach (var engine in _engines.Values)
            {
                engine.Dispose();
            }

            _engines.Dispose();
        }
    }
}
