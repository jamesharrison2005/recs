using Microsoft.ML;
using Microsoft.ML.Trainers;
using Recs.Application.Common.Interfaces;
using Recs.ML.Models;

namespace Recs.ML.Training;

/// <summary>
/// Constructs the ML pipeline: load ratings via repository → train/test split → Matrix Factorization → evaluation.
/// </summary>
public sealed class Pipeline
{
    private readonly IRatingRepository _ratingRepo;
    private readonly string _modelPath; // e.g. "ml-model.zip"

    public Pipeline(IRatingRepository ratingRepo, string modelPath = "ml-model.zip")
    {
        _ratingRepo = ratingRepo;
        _modelPath = modelPath;
    }

    /// <summary>
    /// Build the MLContext + pipeline and fit the MatrixFactorization model on the train split.
    /// Call TrainAsync() to fit the model on data and persist it to disk.
    /// </summary>
    public async Task<(ITransformer Model, IDataView TrainSet, IDataView TestSet)> BuildPipelineAsync(
        CancellationToken cancellationToken = default)
    {
        var ml = new MLContext(seed: 42);

        // 1. Load rating triples (skipping review text) from repository
        var entries = await _ratingRepo.GetRatingEntriesAsync(cancellationToken);
        var ratings = entries.Select(r => new RatingData
        {
            UserId = r.UserId,
            ItemId = r.ItemId,
            Score = r.Score
        });

        var data = ml.Data.LoadFromEnumerable(ratings);

        // 2. Train/Test split (80/20 by default)
        var trainTestSplit = ml.Data.TrainTestSplit(data, testFraction: 0.2, seed: 42);

        // 3. MatrixFactorizationTrainer
        // Copy the label first so the output schema contains a prediction named "Score"
        // and the original label under "Label" — otherwise both land on "Score".
        var pipeline = ml.Transforms.CopyColumns("Label", nameof(RatingData.Score))
            .Append(ml.Transforms.Conversion.MapValueToKey(nameof(RatingData.UserId)))
            .Append(ml.Transforms.Conversion.MapValueToKey(nameof(RatingData.ItemId)))
            .Append(ml.Recommendation().Trainers.MatrixFactorization(new MatrixFactorizationTrainer.Options
            {
                MatrixColumnIndexColumnName = nameof(RatingData.UserId),
                MatrixRowIndexColumnName = nameof(RatingData.ItemId),
                LabelColumnName = "Label",
                NumberOfIterations = 20,
                ApproximationRank = 50,
                LearningRate = 0.01f
            }));

        // 4. Train the model
        var model = pipeline.Fit(trainTestSplit.TrainSet);

        return (model, trainTestSplit.TrainSet, trainTestSplit.TestSet);
    }

    /// <summary>
    /// Train the model, persist it to disk and return the training artifacts so callers
    /// can run evaluation without training twice.
    /// </summary>
    public async Task<(ITransformer Model, IDataView TrainSet, IDataView TestSet)> TrainAsync(
        CancellationToken cancellationToken = default)
    {
        var ml = new MLContext(seed: 42);
        var (model, trainSet, testSet) = await BuildPipelineAsync(cancellationToken);
        ml.Model.Save(model, trainSet.Schema, _modelPath);
        return (model, trainSet, testSet);
    }
}
