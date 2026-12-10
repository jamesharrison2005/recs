using Microsoft.ML;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;

namespace Recs.ML.Training;

public sealed record RankingMetrics(
    int TopK,
    float RelevanceThreshold,
    int EvaluatedUsers,
    double PrecisionAtK,
    double RecallAtK,
    double HitRateAtK);

/// <summary>
/// Computes regression (RMSE, R², MAE) and top-K ranking (Precision@K, Recall@K, HitRate@K)
/// metrics on a trained model and held-out test data.
/// </summary>
public sealed class Evaluator
{
    public double Rmse { get; }
    public double R2 { get; }
    public double Mae { get; }

    public int TopK { get; }
    public float RelevanceThreshold { get; }
    public int EvaluatedUsers { get; }
    public double PrecisionAtK { get; }
    public double RecallAtK { get; }
    public double HitRateAtK { get; }

    public Evaluator(ITransformer model, IDataView testSet)
    {
        var (rmse, r2, mae) = EvaluateRegression(model, testSet);
        Rmse = rmse;
        R2 = r2;
        Mae = mae;
    }

    public Evaluator(
        TrainingArtifacts artifacts,
        int topK = 10,
        float relevanceThreshold = 4.0f,
        int maxUsersToEvaluate = 500,
        int seed = 42)
    {
        ArgumentNullException.ThrowIfNull(artifacts);

        var (rmse, r2, mae) = EvaluateRegression(artifacts.Model, artifacts.TestSet);
        Rmse = rmse;
        R2 = r2;
        Mae = mae;

        using var scorer = new RatingScorer(artifacts.Model);
        var ranking = EvaluateRanking(
            scorer,
            artifacts.TrainEntries,
            artifacts.TestEntries,
            topK,
            relevanceThreshold,
            maxUsersToEvaluate,
            seed);

        TopK = ranking.TopK;
        RelevanceThreshold = ranking.RelevanceThreshold;
        EvaluatedUsers = ranking.EvaluatedUsers;
        PrecisionAtK = ranking.PrecisionAtK;
        RecallAtK = ranking.RecallAtK;
        HitRateAtK = ranking.HitRateAtK;
    }

    public static RankingMetrics EvaluateRanking(
        IRatingScorer scorer,
        IReadOnlyList<RatingEntry> trainEntries,
        IReadOnlyList<RatingEntry> testEntries,
        int topK = 10,
        float relevanceThreshold = 4.0f,
        int maxUsersToEvaluate = 500,
        int seed = 42)
    {
        ArgumentNullException.ThrowIfNull(scorer);
        if (topK <= 0)
            throw new ArgumentOutOfRangeException(nameof(topK), "topK must be greater than zero.");

        if (!scorer.IsModelLoaded || testEntries.Count == 0)
            return new RankingMetrics(topK, relevanceThreshold, 0, 0.0, 0.0, 0.0);

        var catalog = trainEntries
            .Concat(testEntries)
            .Select(e => e.ItemId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var trainByUser = trainEntries
            .GroupBy(e => e.UserId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => new HashSet<string>(g.Select(e => e.ItemId), StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

        var relevantByUser = testEntries
            .Where(e => e.Score >= relevanceThreshold)
            .GroupBy(e => e.UserId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => new HashSet<string>(g.Select(e => e.ItemId), StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

        if (relevantByUser.Count == 0)
            return new RankingMetrics(topK, relevanceThreshold, 0, 0.0, 0.0, 0.0);

        var targetUsers = relevantByUser.Keys
            .OrderBy(u => u, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (maxUsersToEvaluate > 0 && targetUsers.Count > maxUsersToEvaluate)
        {
            var rng = new Random(seed);
            for (int i = targetUsers.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (targetUsers[i], targetUsers[j]) = (targetUsers[j], targetUsers[i]);
            }
            targetUsers = targetUsers.Take(maxUsersToEvaluate).ToList();
        }

        double precisionSum = 0.0;
        double recallSum = 0.0;
        int hitUsers = 0;
        int evaluated = 0;

        foreach (var userId in targetUsers)
        {
            var relevantItems = relevantByUser[userId];
            trainByUser.TryGetValue(userId, out var seenInTrain);

            var candidates = seenInTrain is null
                ? catalog
                : catalog.Where(id => !seenInTrain.Contains(id)).ToList();

            if (candidates.Count == 0)
                continue;

            var topRecommended = scorer.ScoreBatch(userId, candidates)
                .OrderByDescending(s => s.Score)
                .ThenBy(s => s.ItemId, StringComparer.OrdinalIgnoreCase)
                .Take(topK)
                .ToList();

            if (topRecommended.Count == 0)
                continue;

            int hits = topRecommended.Count(r => relevantItems.Contains(r.ItemId));
            precisionSum += (double)hits / topK;
            recallSum += (double)hits / relevantItems.Count;
            if (hits > 0)
                hitUsers++;

            evaluated++;
        }

        if (evaluated == 0)
            return new RankingMetrics(topK, relevanceThreshold, 0, 0.0, 0.0, 0.0);

        return new RankingMetrics(
            topK,
            relevanceThreshold,
            evaluated,
            precisionSum / evaluated,
            recallSum / evaluated,
            (double)hitUsers / evaluated);
    }

    private static (double Rmse, double R2, double Mae) EvaluateRegression(ITransformer model, IDataView testSet)
    {
        var ml = new MLContext(seed: 42);
        var predictions = model.Transform(testSet);

        // Regression metrics (RMSE, R^2, MAE) against the original label.
        // The training pipeline copies the label to "Label" so the transformed schema carries
        // both the prediction ("Score") and the ground truth ("Label").
        var metrics = ml.Regression.Evaluate(predictions, "Label", scoreColumnName: "Score");
        return (metrics.RootMeanSquaredError, metrics.RSquared, metrics.MeanAbsoluteError);
    }
}
