using Microsoft.ML;
using Recs.Application.Models;

namespace Recs.ML.Training;

/// <summary>
/// Artifacts produced by a single training run, carrying both the ML.NET views
/// for regression evaluation and the raw rating splits for top-K ranking metrics.
/// </summary>
public sealed record TrainingArtifacts(
    ITransformer Model,
    IDataView TrainSet,
    IDataView TestSet,
    IReadOnlyList<RatingEntry> TrainEntries,
    IReadOnlyList<RatingEntry> TestEntries);
