using Microsoft.ML;
using Microsoft.ML.Trainers;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.ML.Models;

namespace Recs.ML.Training;

/// <summary>
/// Constructs the ML pipeline: load ratings via repository → stratified train/test split → Matrix Factorization → evaluation.
/// </summary>
public sealed class Pipeline
{
    private readonly IRatingRepository _ratingRepo;
    private readonly string _modelPath; // e.g. "ml-model.zip"
    private readonly int _numberOfIterations;
    private readonly int _approximationRank;
    private readonly double _learningRate;
    private readonly double _lambda;

    public Pipeline(
        IRatingRepository ratingRepo,
        string modelPath = "ml-model.zip",
        int numberOfIterations = 50,
        int approximationRank = 16,
        double learningRate = 0.05,
        double lambda = 0.05)
    {
        _ratingRepo = ratingRepo;
        _modelPath = modelPath;
        _numberOfIterations = Math.Clamp(numberOfIterations, 5, 500);
        _approximationRank = Math.Clamp(approximationRank, 4, 256);
        _learningRate = Math.Clamp(learningRate, 0.001, 0.5);
        _lambda = Math.Clamp(lambda, 0.0, 1.0);
    }

    /// <summary>
    /// Build the MLContext + pipeline and fit the MatrixFactorization model on the train split.
    /// Call TrainAsync() to fit the model on data and persist it to disk.
    /// </summary>
    public async Task<TrainingArtifacts> BuildPipelineAsync(
        double testFraction = 0.2,
        int seed = 42,
        CancellationToken cancellationToken = default)
    {
        var ml = new MLContext(seed: seed);

        // 1. Load rating triples (skipping review text) from repository
        var entries = await _ratingRepo.GetRatingEntriesAsync(cancellationToken);

        // 2. Deterministic per-user stratified train/test split so evaluated users
        //    exist in the training matrix and raw string IDs are preserved for ranking metrics.
        var (trainEntries, testEntries) = SplitByUser(entries, testFraction, seed);

        var trainSet = ml.Data.LoadFromEnumerable(ToRatingData(trainEntries));
        var testSet = ml.Data.LoadFromEnumerable(ToRatingData(testEntries));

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
                NumberOfIterations = _numberOfIterations,
                ApproximationRank = _approximationRank,
                LearningRate = _learningRate,
                Lambda = _lambda
            }));

        // 4. Train the model
        var model = pipeline.Fit(trainSet);

        return new TrainingArtifacts(model, trainSet, testSet, trainEntries, testEntries);
    }

    /// <summary>
    /// Train the model, persist it to disk and return the training artifacts so callers
    /// can run regression and ranking evaluation without training twice.
    /// </summary>
    public async Task<TrainingArtifacts> TrainAsync(
        double testFraction = 0.2,
        int seed = 42,
        CancellationToken cancellationToken = default)
    {
        var ml = new MLContext(seed: seed);
        var artifacts = await BuildPipelineAsync(testFraction, seed, cancellationToken);
        ml.Model.Save(artifacts.Model, artifacts.TrainSet.Schema, _modelPath);
        return artifacts;
    }

    internal static (IReadOnlyList<RatingEntry> Train, IReadOnlyList<RatingEntry> Test) SplitByUser(
        IReadOnlyList<RatingEntry> entries,
        double testFraction = 0.2,
        int seed = 42)
    {
        if (entries.Count == 0)
            return (Array.Empty<RatingEntry>(), Array.Empty<RatingEntry>());

        var clampedFraction = Math.Clamp(testFraction, 0.05, 0.5);
        var rng = new Random(seed);
        var train = new List<RatingEntry>(entries.Count);
        var test = new List<RatingEntry>(entries.Count / 4);

        var byUser = entries
            .GroupBy(e => e.UserId, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var group in byUser)
        {
            var userRatings = group
                .OrderBy(e => e.ItemId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (userRatings.Count < 2)
            {
                train.AddRange(userRatings);
                continue;
            }

            Shuffle(userRatings, rng);
            var testCount = Math.Clamp((int)Math.Round(userRatings.Count * clampedFraction), 1, userRatings.Count - 1);

            for (int i = 0; i < testCount; i++)
                test.Add(userRatings[i]);
            for (int i = testCount; i < userRatings.Count; i++)
                train.Add(userRatings[i]);
        }

        // Fallback if every user had only a single rating and there are at least 2 rows overall.
        if (test.Count == 0 && train.Count >= 2)
        {
            Shuffle(train, rng);
            var testCount = Math.Clamp((int)Math.Round(train.Count * clampedFraction), 1, train.Count - 1);
            test.AddRange(train.Take(testCount));
            train.RemoveRange(0, testCount);
        }

        return (train, test);
    }

    private static IEnumerable<RatingData> ToRatingData(IReadOnlyList<RatingEntry> entries) =>
        entries.Select(r => new RatingData
        {
            UserId = r.UserId,
            ItemId = r.ItemId,
            Score = r.Score
        });

    private static void Shuffle<T>(IList<T> list, Random rng)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
