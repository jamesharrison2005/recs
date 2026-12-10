using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;
using Recs.Infrastructure.Persistence.Repositories;
using Recs.ML;
using Recs.ML.Training;
using Recs.Tests.Infrastructure;

namespace Recs.Tests.ML;

public class PipelineTests
{
    private static readonly GeoLocation Douglas = new(54.1500, -4.4800);

    [Fact]
    public async Task BuildPipelineAsync_PerUserStratifiedSplit_HasNoLeakage_AndEvaluatesMetrics()
    {
        using var db = new SqliteTestDatabase();
        SeedDenseMatrix(db, users: 8, items: 10);

        using var context = db.CreateContext();
        var pipeline = new Pipeline(new RatingRepository(context));
        var artifacts = await pipeline.BuildPipelineAsync(testFraction: 0.2, seed: 42);

        Assert.NotEmpty(artifacts.TrainEntries);
        Assert.NotEmpty(artifacts.TestEntries);

        // No (UserId, ItemId) pair should appear in both train and test.
        var trainPairs = artifacts.TrainEntries
            .Select(e => $"{e.UserId}|{e.ItemId}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.All(artifacts.TestEntries, testEntry =>
            Assert.DoesNotContain($"{testEntry.UserId}|{testEntry.ItemId}", trainPairs));

        // Every evaluated user in test should exist in train.
        var trainUsers = artifacts.TrainEntries
            .Select(e => e.UserId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.All(artifacts.TestEntries, testEntry =>
            Assert.Contains(testEntry.UserId, trainUsers));

        var evaluator = new Evaluator(artifacts, topK: 5, relevanceThreshold: 4.0f, maxUsersToEvaluate: 0);
        Assert.False(double.IsNaN(evaluator.Rmse));
        Assert.False(double.IsNaN(evaluator.Mae));
        Assert.True(evaluator.EvaluatedUsers > 0);
        Assert.InRange(evaluator.PrecisionAtK, 0.0, 1.0);
        Assert.InRange(evaluator.RecallAtK, 0.0, 1.0);
        Assert.InRange(evaluator.HitRateAtK, 0.0, 1.0);
    }

    [Fact]
    public async Task TrainAsync_SavesModelToDisk_AndRatingScorerReloadsIt()
    {
        using var db = new SqliteTestDatabase();
        SeedDenseMatrix(db, users: 6, items: 6);

        var tempModelPath = Path.Combine(Path.GetTempPath(), $"recs-test-{Guid.NewGuid():N}.zip");
        try
        {
            using var context = db.CreateContext();
            var pipeline = new Pipeline(new RatingRepository(context), tempModelPath);
            await pipeline.TrainAsync();

            Assert.True(File.Exists(tempModelPath));

            using var scorer = new RatingScorer(tempModelPath);
            Assert.True(scorer.IsModelLoaded);

            var scores = scorer.ScoreBatch("u0", ["i0", "i1", "i2"]);
            Assert.NotEmpty(scores);
            Assert.All(scores, s => Assert.InRange(s.Score, 1.0f, 5.0f));
        }
        finally
        {
            if (File.Exists(tempModelPath))
                File.Delete(tempModelPath);
        }
    }

    [Fact]
    public void EvaluateRanking_ComputesExactPrecisionRecallAndHitRate_ExcludingTrainItems()
    {
        // Catalog: i1, i2, i3, i4, i5
        // u1 trained on i1; held-out relevant (>=4.0): i2, i3; held-out irrelevant: i4 (2.0)
        // u2 trained on i2; held-out relevant (>=4.0): i5
        var train = new List<RatingEntry>
        {
            new("u1", "i1", 5.0f),
            new("u2", "i2", 5.0f)
        };
        var test = new List<RatingEntry>
        {
            new("u1", "i2", 5.0f),
            new("u1", "i3", 4.0f),
            new("u1", "i4", 2.0f),
            new("u2", "i5", 4.5f)
        };

        // Top-2 unseen for u1: [i2 (hit), i4 (miss)] -> P@2 = 1/2 = 0.5, R@2 = 1/2 = 0.5, Hit = 1
        // Top-2 unseen for u2: [i1 (miss), i3 (miss)] -> P@2 = 0/2 = 0.0, R@2 = 0/1 = 0.0, Hit = 0
        // Average across 2 users: P@2 = 0.25, R@2 = 0.25, HitRate@2 = 0.50
        var scorer = new StubPerUserScorer(new Dictionary<string, Dictionary<string, float>>
        {
            ["u1"] = new() { ["i1"] = 5.0f, ["i2"] = 4.9f, ["i4"] = 4.5f, ["i3"] = 3.0f, ["i5"] = 2.0f },
            ["u2"] = new() { ["i2"] = 5.0f, ["i1"] = 4.8f, ["i3"] = 4.2f, ["i4"] = 3.0f, ["i5"] = 1.5f }
        });

        var metrics = Evaluator.EvaluateRanking(scorer, train, test, topK: 2, relevanceThreshold: 4.0f, maxUsersToEvaluate: 0);

        Assert.Equal(2, metrics.TopK);
        Assert.Equal(2, metrics.EvaluatedUsers);
        Assert.Equal(0.25, metrics.PrecisionAtK, precision: 6);
        Assert.Equal(0.25, metrics.RecallAtK, precision: 6);
        Assert.Equal(0.50, metrics.HitRateAtK, precision: 6);
    }

    private static void SeedDenseMatrix(SqliteTestDatabase db, int users, int items)
    {
        using var context = db.CreateContext();

        for (int u = 0; u < users; u++)
            context.Users.Add(new User($"u{u}", $"name-u{u}"));

        for (int i = 0; i < items; i++)
            context.Items.Add(Item.CreateRestaurant($"i{i}", $"Item {i}", "Restaurant", PriceTier.Budget, Douglas));

        int r = 0;
        for (int u = 0; u < users; u++)
        {
            for (int i = 0; i < items; i++)
            {
                float score = ((u + i) % 5) + 1.0f;
                context.Ratings.Add(new Rating($"r{r++}", $"u{u}", $"i{i}", score));
            }
        }

        context.SaveChanges();
    }

    private sealed class StubPerUserScorer : IRatingScorer
    {
        private readonly Dictionary<string, Dictionary<string, float>> _scores;

        public StubPerUserScorer(Dictionary<string, Dictionary<string, float>> scores) => _scores = scores;

        public bool IsModelLoaded => true;

        public IReadOnlyList<(string ItemId, float Score)> ScoreBatch(string userId, IEnumerable<string> itemIds)
        {
            if (!_scores.TryGetValue(userId, out var map))
                return Array.Empty<(string, float)>();

            return itemIds
                .Where(map.ContainsKey)
                .Select(id => (id, map[id]))
                .ToList();
        }
    }
}
