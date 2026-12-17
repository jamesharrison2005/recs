using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Application.Services;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;
using Recs.Infrastructure.Persistence.Repositories;
using Recs.ML;
using Recs.ML.ColdStart;
using Recs.ML.Training;
using Recs.Tests.Infrastructure;

namespace Recs.Tests.ML;

public class HybridAndLocationTests
{
    // Douglas vs Ramsey on the Isle of Man (~20 km apart)
    private static readonly GeoLocation Douglas = new(54.1523, -4.4861);
    private static readonly GeoLocation DouglasNearby = new(54.1550, -4.4800); // ~0.5 km from Douglas
    private static readonly GeoLocation Ramsey = new(54.3227, -4.3853);        // ~20 km from Douglas

    [Fact]
    public async Task ContentBasedProvider_EnforcesMaxTravelDistance_AndScoresPreferences()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        context.Items.AddRange(
            Item.CreateRestaurant("near-match", "Harbour Pub", "Pub", PriceTier.Moderate, DouglasNearby, tags: ["seafood", "live-music"]),
            Item.CreateRestaurant("near-other", "Quick Cafe", "Cafe", PriceTier.Budget, DouglasNearby, tags: ["coffee"]),
            Item.CreateRestaurant("far-match", "Ramsey Pub", "Pub", PriceTier.Moderate, Ramsey, tags: ["seafood", "live-music"]));

        var prefs = new UserPreferences(
            preferredCategories: ["Pub"],
            preferredPriceTiers: [PriceTier.Moderate],
            preferredTags: ["seafood"],
            maxTravelDistanceKm: 5.0);

        context.Users.Add(new User("u1", "u1", Douglas, prefs));
        context.SaveChanges();

        var provider = new ContentBasedProvider(new UserRepository(context), new ItemRepository(context));
        var results = await provider.GetContentBasedAsync("u1", 10);

        Assert.Equal(2, results.Count);
        Assert.DoesNotContain(results, r => r.ItemId == "far-match");
        Assert.Equal("near-match", results[0].ItemId);
        Assert.True(results[0].Score > results[1].Score);
    }

    [Fact]
    public async Task PredictionService_BlendsCollaborativeAndContent_IntoHybridScore()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        context.Items.AddRange(
            Item.CreateRestaurant("rated-item", "Visited Place", "Cafe", PriceTier.Budget, Douglas),
            Item.CreateRestaurant("collab-fav", "Generic Diner", "Diner", PriceTier.Expensive, Douglas),
            Item.CreateRestaurant("content-fav", "Douglas Pub", "Pub", PriceTier.Budget, Douglas, tags: ["craft-beer"]));

        var prefs = new UserPreferences(
            preferredCategories: ["Pub"],
            preferredPriceTiers: [PriceTier.Budget],
            preferredTags: ["craft-beer"]);

        context.Users.Add(new User("u1", "u1", Douglas, prefs));
        context.Ratings.Add(new Rating("r1", "u1", "rated-item", 4.0f));
        context.SaveChanges();

        var itemRepo = new ItemRepository(context);
        var ratingRepo = new RatingRepository(context);
        var userRepo = new UserRepository(context);
        var provider = new CompositeColdStartProvider(
            new PopularityFallthroughProvider(ratingRepo),
            new ContentBasedProvider(userRepo, itemRepo));

        // Collaborative slightly prefers collab-fav (4.2 vs 3.9),
        // but content strongly prefers content-fav -> hybrid (0.5 / 0.5) should promote content-fav.
        var scorer = new StubRatingScorer(new Dictionary<string, float>
        {
            ["collab-fav"] = 4.2f,
            ["content-fav"] = 3.9f
        });

        var service = new PredictionService(
            itemRepo,
            ratingRepo,
            provider,
            scorer,
            userRepo,
            new HybridScoringOptions { CollaborativeWeight = 0.5f, ContentWeight = 0.5f });

        var results = await service.PredictAsync("u1", 5);

        Assert.Equal(2, results.Count);
        Assert.Equal("content-fav", results[0].Item.Id);
        Assert.All(results, r =>
        {
            Assert.Equal(RecommendationSource.Hybrid, r.Source);
            Assert.NotNull(r.DistanceKm);
        });
    }

    [Fact]
    public async Task PredictionService_WarmUserWithoutPreferencesOrLocation_StaysPureCollaborative()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        context.Items.AddRange(
            Item.CreateRestaurant("rated-item", "Visited", "Cafe", PriceTier.Budget, Douglas),
            Item.CreateRestaurant("cand-1", "Candidate 1", "Pub", PriceTier.Budget, Douglas));

        context.Users.Add(new User("u1", "u1"));
        context.Ratings.Add(new Rating("r1", "u1", "rated-item", 4.0f));
        context.SaveChanges();

        var itemRepo = new ItemRepository(context);
        var ratingRepo = new RatingRepository(context);
        var userRepo = new UserRepository(context);
        var provider = new CompositeColdStartProvider(
            new PopularityFallthroughProvider(ratingRepo),
            new ContentBasedProvider(userRepo, itemRepo));

        var scorer = new StubRatingScorer(new Dictionary<string, float> { ["cand-1"] = 4.6f });
        var service = new PredictionService(itemRepo, ratingRepo, provider, scorer, userRepo);

        var results = await service.PredictAsync("u1", 5);

        Assert.Single(results);
        Assert.Equal(RecommendationSource.Collaborative, results[0].Source);
        Assert.Equal(4.6f, results[0].Score);
        Assert.Null(results[0].DistanceKm);
    }

    [Fact]
    public async Task PredictionService_ColdStartWithPreferences_TopsUpWithPopularity_AndEnforcesDistance()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        context.Items.AddRange(
            Item.CreateRestaurant("near-pub", "Local Pub", "Pub", PriceTier.Budget, DouglasNearby),
            Item.CreateRestaurant("near-cafe", "Popular Cafe", "Cafe", PriceTier.Budget, DouglasNearby),
            Item.CreateRestaurant("far-pub", "Distant Pub", "Pub", PriceTier.Budget, Ramsey));

        context.Users.AddRange(
            new User("cold-user", "cold", Douglas, new UserPreferences(preferredCategories: ["Pub"], maxTravelDistanceKm: 5.0)),
            new User("rater", "rater"));

        context.Ratings.Add(new Rating("r1", "rater", "near-cafe", 5.0f));
        context.SaveChanges();

        var itemRepo = new ItemRepository(context);
        var ratingRepo = new RatingRepository(context);
        var userRepo = new UserRepository(context);
        var provider = new CompositeColdStartProvider(
            new PopularityFallthroughProvider(ratingRepo),
            new ContentBasedProvider(userRepo, itemRepo));

        var service = new PredictionService(itemRepo, ratingRepo, provider, new RatingScorer(modelPath: null), userRepo);

        var results = await service.PredictAsync("cold-user", 5);

        Assert.Equal(2, results.Count);
        Assert.Equal("near-pub", results[0].Item.Id);
        Assert.Equal(RecommendationSource.ContentBased, results[0].Source);
        Assert.Equal("near-cafe", results[1].Item.Id);
        Assert.Equal(RecommendationSource.Popularity, results[1].Source);
        Assert.DoesNotContain(results, r => r.Item.Id == "far-pub");
    }

    [Fact]
    public async Task RatingScorer_IsThreadSafeUnderConcurrentCalls_WithRealTrainedModel()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        // Seed a small dense rating matrix so MatrixFactorization trains cleanly.
        for (int u = 0; u < 8; u++)
            context.Users.Add(new User($"u{u}", $"user-{u}"));

        for (int i = 0; i < 8; i++)
            context.Items.Add(Item.CreateRestaurant($"i{i}", $"Item {i}", "Cafe", PriceTier.Budget, Douglas));

        int rIdx = 0;
        for (int u = 0; u < 8; u++)
        {
            for (int i = 0; i < 8; i++)
            {
                float score = ((u + i) % 5) + 1.0f;
                context.Ratings.Add(new Rating($"r{rIdx++}", $"u{u}", $"i{i}", score));
            }
        }
        context.SaveChanges();

        var pipeline = new Pipeline(new RatingRepository(context));
        var artifacts = await pipeline.BuildPipelineAsync();

        using var scorer = new RatingScorer(artifacts.Model);
        Assert.True(scorer.IsModelLoaded);

        var itemIds = Enumerable.Range(0, 8).Select(i => $"i{i}").ToList();
        var baseline = scorer.ScoreBatch("u0", itemIds);
        Assert.NotEmpty(baseline);

        var tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => scorer.ScoreBatch("u0", itemIds)))
            .ToArray();

        var allResults = await Task.WhenAll(tasks);

        foreach (var run in allResults)
        {
            Assert.Equal(baseline.Count, run.Count);
            for (int idx = 0; idx < baseline.Count; idx++)
            {
                Assert.Equal(baseline[idx].ItemId, run[idx].ItemId);
                Assert.Equal(baseline[idx].Score, run[idx].Score, precision: 4);
            }
        }
    }

    [Fact]
    public async Task PredictionService_ExcludesExpiredEvents_WhileKeepingUpcomingAndOngoingEvents()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        var now = new DateTimeOffset(2026, 7, 10, 12, 0, 0, TimeSpan.Zero);

        context.Items.AddRange(
            Item.CreateEvent("past-event", "TT Concert (Ended)", "Music", PriceTier.Moderate, Douglas,
                eventStart: now.AddDays(-3), eventEnd: now.AddHours(-1)),
            Item.CreateEvent("ongoing-event", "Harbour Market", "Festival", PriceTier.Free, Douglas,
                eventStart: now.AddHours(-2), eventEnd: now.AddHours(4)),
            Item.CreateEvent("upcoming-event", "Peel Jazz Night", "Music", PriceTier.Budget, Douglas,
                eventStart: now.AddDays(2), eventEnd: now.AddDays(2).AddHours(3)),
            Item.CreateRestaurant("pub-1", "Rover's Return", "Pub", PriceTier.Budget, Douglas));

        context.Users.Add(new User("rater", "rater"));
        context.Ratings.AddRange(
            new Rating("r1", "rater", "past-event", 5.0f),
            new Rating("r2", "rater", "ongoing-event", 4.5f),
            new Rating("r3", "rater", "upcoming-event", 4.0f),
            new Rating("r4", "rater", "pub-1", 4.0f));
        context.SaveChanges();

        var itemRepo = new ItemRepository(context);
        var ratingRepo = new RatingRepository(context);
        var userRepo = new UserRepository(context);
        var provider = new CompositeColdStartProvider(
            new PopularityFallthroughProvider(ratingRepo),
            new ContentBasedProvider(userRepo, itemRepo));

        var service = new PredictionService(
            itemRepo,
            ratingRepo,
            provider,
            new RatingScorer(modelPath: null),
            userRepo,
            timeProvider: new FixedTimeProvider(now));

        var results = await service.PredictAsync("unknown-visitor", 10);
        var ids = results.Select(r => r.Item.Id).ToList();

        Assert.DoesNotContain("past-event", ids);
        Assert.Contains("ongoing-event", ids);
        Assert.Contains("upcoming-event", ids);
        Assert.Contains("pub-1", ids);
    }

    [Fact]
    public async Task ContentBasedProvider_BoostsImminentEvents_AheadOfSlightlyCloserEvergreenVenues()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        context.Items.AddRange(
            // Pub right next door (~0 km) -> 1.0 category + 0.5 proximity = 1.50
            Item.CreateRestaurant("nearby-pub", "Corner Pub", "Pub", PriceTier.Moderate, Douglas),
            // Sports match 1.5 km away in 24 hours -> 1.0 category + ~0.425 proximity + 0.35 urgency = ~1.775
            Item.CreateEvent("weekend-match", "FC Isle of Man Match", "Sports", PriceTier.Budget,
                new GeoLocation(54.1476, -4.4995),
                eventStart: now.AddHours(24),
                eventEnd: now.AddHours(26)));

        context.Users.Add(new User(
            "fan",
            "fan",
            Douglas,
            new UserPreferences(preferredCategories: ["Pub", "Sports"], maxTravelDistanceKm: 10.0)));
        context.SaveChanges();

        var provider = new ContentBasedProvider(
            new UserRepository(context),
            new ItemRepository(context),
            timeProvider: new FixedTimeProvider(now));

        var results = await provider.GetContentBasedAsync("fan", 5);

        Assert.Equal(2, results.Count);
        Assert.Equal("weekend-match", results[0].ItemId);
        Assert.True(results[0].Score > results[1].Score);
    }

    [Fact]
    public async Task PredictionService_DeduplicatesRecurringEvents_ToEarliestUpcomingOccurrence()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        context.Items.AddRange(
            Item.CreateEvent("parkrun-1", "Nobles Parkrun (5k)", "Sports", PriceTier.Free, Douglas,
                eventStart: now.AddDays(2), eventEnd: now.AddDays(2).AddHours(1)),
            Item.CreateEvent("parkrun-2", "Nobles Parkrun (5k)", "Sports", PriceTier.Free, Douglas,
                eventStart: now.AddDays(9), eventEnd: now.AddDays(9).AddHours(1)),
            Item.CreateEvent("match-1", "FC Isle of Man", "Sports", PriceTier.Budget, Douglas,
                eventStart: now.AddDays(5), eventEnd: now.AddDays(5).AddHours(2)));

        context.Users.Add(new User("u1", "u1", Douglas, new UserPreferences(preferredCategories: ["Sports"])));
        context.SaveChanges();

        var itemRepo = new ItemRepository(context);
        var ratingRepo = new RatingRepository(context);
        var userRepo = new UserRepository(context);
        var time = new FixedTimeProvider(now);
        var provider = new CompositeColdStartProvider(
            new PopularityFallthroughProvider(ratingRepo),
            new ContentBasedProvider(userRepo, itemRepo, ratingRepo, time));

        var service = new PredictionService(itemRepo, ratingRepo, provider, new RatingScorer(modelPath: null), userRepo, timeProvider: time);
        var results = await service.PredictAsync("u1", 10);

        Assert.Equal(2, results.Count);
        Assert.Single(results, r => r.Item.Name == "Nobles Parkrun (5k)");
        Assert.Equal("parkrun-1", results.Single(r => r.Item.Name == "Nobles Parkrun (5k)").Item.Id);
    }

    [Fact]
    public async Task PredictionService_EnforcesTravelModeMinutes_AndEventReachability()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        // Ramsey is ~20 km from Douglas (~37 min drive, ~310+ min walk).
        // Event ending in 20 minutes at Ramsey cannot be reached by driving (takes ~37 min).
        context.Items.AddRange(
            Item.CreateEvent("ramsey-ending-soon", "Ramsey Ending Soon", "Sports", PriceTier.Free, Ramsey,
                eventStart: now.AddHours(-1), eventEnd: now.AddMinutes(20)),
            Item.CreateEvent("ramsey-later", "Ramsey Evening Match", "Sports", PriceTier.Free, Ramsey,
                eventStart: now.AddHours(4), eventEnd: now.AddHours(6)),
            Item.CreateEvent("douglas-soon", "Douglas Nearby Match", "Sports", PriceTier.Free, DouglasNearby,
                eventStart: now.AddHours(1), eventEnd: now.AddHours(3)));

        context.Users.Add(new User("u1", "u1", Douglas, new UserPreferences(preferredCategories: ["Sports"])));
        context.SaveChanges();

        var itemRepo = new ItemRepository(context);
        var ratingRepo = new RatingRepository(context);
        var userRepo = new UserRepository(context);
        var time = new FixedTimeProvider(now);
        var provider = new CompositeColdStartProvider(
            new PopularityFallthroughProvider(ratingRepo),
            new ContentBasedProvider(userRepo, itemRepo, ratingRepo, time));

        var service = new PredictionService(itemRepo, ratingRepo, provider, new RatingScorer(modelPath: null), userRepo, timeProvider: time);

        // Driving without max time -> ramsey-ending-soon excluded as unreachable; ramsey-later & douglas-soon kept.
        var driveResults = await service.PredictAsync("u1", 10, new ItemFilter { TravelMode = TravelMode.Drive });
        Assert.DoesNotContain(driveResults, r => r.Item.Id == "ramsey-ending-soon");
        Assert.Contains(driveResults, r => r.Item.Id == "ramsey-later");
        Assert.Contains(driveResults, r => r.Item.Id == "douglas-soon");
        Assert.All(driveResults, r =>
        {
            Assert.Equal(TravelMode.Drive, r.TravelMode);
            Assert.NotNull(r.EstimatedTravelMinutes);
        });

        // Walking with maxTravelMinutes = 15 -> only douglas-soon (~8 min walk) survives.
        var walkResults = await service.PredictAsync("u1", 10, new ItemFilter { TravelMode = TravelMode.Walk, MaxTravelMinutes = 15 });
        Assert.Single(walkResults);
        Assert.Equal("douglas-soon", walkResults[0].Item.Id);
        Assert.Equal(TravelMode.Walk, walkResults[0].TravelMode);
        Assert.True(walkResults[0].EstimatedTravelMinutes <= 15);
    }

    [Fact]
    public async Task ContentBasedProvider_LearnsTastesFromUserRatings_WithoutExplicitPreferences()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        context.Items.AddRange(
            Item.CreateRestaurant("liked-seafood", "Little Fish", "Seafood", PriceTier.Moderate, Douglas, tags: ["seafood", "harbour"]),
            Item.CreateRestaurant("disliked-fast", "Burger Box", "Fast Food", PriceTier.Budget, Douglas, tags: ["burgers", "fast-food"]),
            Item.CreateRestaurant("unrated-seafood", "Harbour Catch", "Seafood", PriceTier.Moderate, Douglas, tags: ["seafood", "harbour"]),
            Item.CreateRestaurant("unrated-fast", "Fries Express", "Fast Food", PriceTier.Budget, Douglas, tags: ["burgers", "fast-food"]));

        // User has NO explicit preferences — only ratings!
        context.Users.Add(new User("learner", "learner"));
        context.Ratings.AddRange(
            new Rating("r1", "learner", "liked-seafood", 5.0f),
            new Rating("r2", "learner", "disliked-fast", 1.0f));
        context.SaveChanges();

        var itemRepo = new ItemRepository(context);
        var ratingRepo = new RatingRepository(context);
        var userRepo = new UserRepository(context);
        var provider = new CompositeColdStartProvider(
            new PopularityFallthroughProvider(ratingRepo),
            new ContentBasedProvider(userRepo, itemRepo, ratingRepo));

        var service = new PredictionService(itemRepo, ratingRepo, provider, new RatingScorer(modelPath: null), userRepo);
        var results = await service.PredictAsync("learner", 5);

        Assert.NotEmpty(results);
        Assert.Equal("unrated-seafood", results[0].Item.Id);
        Assert.Equal(RecommendationSource.ContentBased, results[0].Source);
        Assert.Contains(results[0].Reasons, r => r.Contains("Similar to Little Fish (5★)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ContentBasedProvider_DoesNotUrgencyBoostMultiMonthExhibitions_OverWeekendMatches()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        context.Items.AddRange(
            // 6-month exhibition already open -> should NOT get short-event urgency boost
            Item.CreateEvent("long-exhibition", "6-Month Photo Exhibition", "Arts & Culture", PriceTier.Free, Douglas,
                eventStart: now.AddDays(-60), eventEnd: now.AddDays(90)),
            // 2-hour Saturday event in 36 hours -> SHOULD get +0.35 urgency boost
            Item.CreateEvent("weekend-gig", "Saturday Concert", "Arts & Culture", PriceTier.Free, Douglas,
                eventStart: now.AddHours(36), eventEnd: now.AddHours(38)));

        context.Users.Add(new User("u1", "u1", Douglas, new UserPreferences(preferredCategories: ["Arts & Culture"])));
        context.SaveChanges();

        var itemRepo = new ItemRepository(context);
        var ratingRepo = new RatingRepository(context);
        var userRepo = new UserRepository(context);
        var time = new FixedTimeProvider(now);
        var provider = new CompositeColdStartProvider(
            new PopularityFallthroughProvider(ratingRepo),
            new ContentBasedProvider(userRepo, itemRepo, ratingRepo, time));

        var service = new PredictionService(itemRepo, ratingRepo, provider, new RatingScorer(modelPath: null), userRepo, timeProvider: time);
        var results = await service.PredictAsync("u1", 5);

        Assert.Equal(2, results.Count);
        Assert.Equal("weekend-gig", results[0].Item.Id);
        Assert.True(results[0].Score > results[1].Score);
        Assert.Contains(results[0].Reasons, r => r.Contains("48 hours", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(results[1].Reasons, r => r.Contains("48 hours", StringComparison.OrdinalIgnoreCase));

        // ThisWeekendOnly should exclude the 6-month exhibition and keep the weekend concert.
        var weekendOnly = await service.PredictAsync("u1", 5, new ItemFilter { ThisWeekendOnly = true });
        Assert.Single(weekendOnly);
        Assert.Equal("weekend-gig", weekendOnly[0].Item.Id);
    }

    [Fact]
    public async Task PredictionService_SupportsIndoorOnly_SportsUmbrella_AndCategoryDiversity()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        context.Items.AddRange(
            Item.CreateRestaurant("pub-1", "Pub 1", "Pub", PriceTier.Moderate, Douglas, tags: ["pub"]),
            Item.CreateRestaurant("pub-2", "Pub 2", "Pub", PriceTier.Moderate, Douglas, tags: ["pub"]),
            Item.CreateRestaurant("pub-3", "Pub 3", "Pub", PriceTier.Moderate, Douglas, tags: ["pub"]),
            Item.CreateRestaurant("pub-4", "Pub 4", "Pub", PriceTier.Moderate, Douglas, tags: ["pub"]),
            Item.CreateActivity("climb-1", "Hot Rocks Climbing", "Climbing", PriceTier.Budget, Douglas, tags: ["climbing", "indoor", "sports"]),
            Item.CreateActivity("cycle-1", "South Barrule MTB", "Cycling", PriceTier.Free, Douglas, tags: ["cycling", "outdoor", "sports"]),
            Item.CreateActivity("walk-1", "Coastal Path", "Outdoor & Walking", PriceTier.Free, Douglas, tags: ["walking", "outdoor"]));

        context.Users.Add(new User(
            "u-div",
            "u-div",
            Douglas,
            new UserPreferences(preferredCategories: ["Pub", "Cycling", "Climbing", "Outdoor & Walking"])));
        context.SaveChanges();

        var itemRepo = new ItemRepository(context);
        var ratingRepo = new RatingRepository(context);
        var userRepo = new UserRepository(context);
        var provider = new CompositeColdStartProvider(
            new PopularityFallthroughProvider(ratingRepo),
            new ContentBasedProvider(userRepo, itemRepo, ratingRepo));

        var service = new PredictionService(itemRepo, ratingRepo, provider, new RatingScorer(modelPath: null), userRepo);

        // 1. Diversity cap: with n=6 and MaxPerCategory=2, at most 2 Pubs appear so Cycling/Climbing/Walking get surfaced.
        var diverse = await service.PredictAsync("u-div", 6, new ItemFilter { MaxPerCategory = 2 });
        Assert.Equal(6, diverse.Count);
        Assert.True(diverse.Count(r => r.Item.Category == "Pub") <= 3); // 2 in first pass + at most 1 backfill
        Assert.Contains(diverse, r => r.Item.Id == "cycle-1");
        Assert.Contains(diverse, r => r.Item.Id == "climb-1");

        // 2. Sports umbrella: itemType="Sports" includes Cycling and Climbing.
        var sports = await service.PredictAsync("u-div", 10, new ItemFilter { ItemType = "Sports" });
        Assert.Contains(sports, r => r.Item.Id == "cycle-1");
        Assert.Contains(sports, r => r.Item.Id == "climb-1");
        Assert.DoesNotContain(sports, r => r.Item.Id == "pub-1");

        // 3. IndoorOnly: excludes outdoor Cycling & Coastal Path while keeping indoor Climbing and Pubs.
        var indoor = await service.PredictAsync("u-div", 10, new ItemFilter { IndoorOnly = true });
        Assert.Contains(indoor, r => r.Item.Id == "climb-1");
        Assert.Contains(indoor, r => r.Item.Id == "pub-1");
        Assert.DoesNotContain(indoor, r => r.Item.Id == "cycle-1");
        Assert.DoesNotContain(indoor, r => r.Item.Id == "walk-1");
    }

    [Fact]
    public async Task PredictionService_RanksVerifiedItemsHigher_AndEnforcesVerifiedOnlyFilter()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

        context.Items.AddRange(
            Item.CreateEvent("verified-gig", "Verified Ticketed Gig", "Live Music", PriceTier.Moderate, Douglas,
                eventStart: now.AddDays(3), eventEnd: now.AddDays(3).AddHours(3),
                verificationStatus: VerificationStatus.ConfirmedTicketed, confidenceScore: 0.95f),
            Item.CreateEvent("unverified-gig", "Unverified Scraped Gig", "Live Music", PriceTier.Moderate, Douglas,
                eventStart: now.AddDays(3), eventEnd: now.AddDays(3).AddHours(3),
                verificationStatus: VerificationStatus.Unverified, confidenceScore: 0.50f),
            Item.CreateEvent("recurring-ride", "Weekly Club Ride", "Live Music", PriceTier.Moderate, Douglas,
                eventStart: now.AddDays(3), eventEnd: now.AddDays(3).AddHours(3),
                verificationStatus: VerificationStatus.ScheduledRecurring, confidenceScore: 0.65f));

        context.Users.Add(new User("u-trust", "u-trust", Douglas, new UserPreferences(preferredCategories: ["Live Music"])));
        context.SaveChanges();

        var itemRepo = new ItemRepository(context);
        var ratingRepo = new RatingRepository(context);
        var userRepo = new UserRepository(context);
        var time = new FixedTimeProvider(now);
        var provider = new CompositeColdStartProvider(
            new PopularityFallthroughProvider(ratingRepo),
            new ContentBasedProvider(userRepo, itemRepo, ratingRepo, time));

        var service = new PredictionService(itemRepo, ratingRepo, provider, new RatingScorer(modelPath: null), userRepo, timeProvider: time);

        // Confidence weighting ranks ConfirmedTicketed #1 over identical ScheduledRecurring and Unverified items.
        var all = await service.PredictAsync("u-trust", 5);
        Assert.Equal(3, all.Count);
        Assert.Equal("verified-gig", all[0].Item.Id);
        Assert.Equal("recurring-ride", all[1].Item.Id);
        Assert.Equal("unverified-gig", all[2].Item.Id);
        Assert.Contains(all[0].Reasons, r => r.Contains("Verified ticketed", StringComparison.OrdinalIgnoreCase));

        // VerifiedOnly excludes Unverified and ScheduledRecurring items.
        var verifiedOnly = await service.PredictAsync("u-trust", 5, new ItemFilter { VerifiedOnly = true });
        var single = Assert.Single(verifiedOnly);
        Assert.Equal("verified-gig", single.Item.Id);
    }

    [Fact]
    public async Task PredictionService_WeatherAware_BoostsIndoorOnRainyDays_AndOutdoorOnClearDays()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        context.Items.AddRange(
            Item.CreateActivity("indoor-climb", "Hot Rocks Climbing", "Climbing", PriceTier.Budget, Douglas, tags: ["climbing", "indoor"]),
            Item.CreateActivity("outdoor-mtb", "South Barrule MTB", "Cycling", PriceTier.Budget, Douglas, tags: ["cycling", "outdoor"]));

        context.Users.Add(new User(
            "u-weather",
            "u-weather",
            Douglas,
            new UserPreferences(preferredCategories: ["Climbing", "Cycling"])));
        context.SaveChanges();

        var itemRepo = new ItemRepository(context);
        var ratingRepo = new RatingRepository(context);
        var userRepo = new UserRepository(context);
        var provider = new CompositeColdStartProvider(
            new PopularityFallthroughProvider(ratingRepo),
            new ContentBasedProvider(userRepo, itemRepo, ratingRepo));

        var rainyWeather = new StubWeatherService(new WeatherSnapshot(8.0, 2.5, 42.0, 63, DateTimeOffset.UtcNow));
        var rainyService = new PredictionService(itemRepo, ratingRepo, provider, new RatingScorer(modelPath: null), userRepo, weatherService: rainyWeather);
        var rainyRecs = await rainyService.PredictAsync("u-weather", 5, new ItemFilter { WeatherAware = true });

        Assert.Equal("indoor-climb", rainyRecs[0].Item.Id);
        Assert.Contains(rainyRecs[0].Reasons, r => r.Contains("Indoor pick", StringComparison.OrdinalIgnoreCase));

        var sunnyWeather = new StubWeatherService(new WeatherSnapshot(16.0, 0.0, 12.0, 0, DateTimeOffset.UtcNow));
        var sunnyService = new PredictionService(itemRepo, ratingRepo, provider, new RatingScorer(modelPath: null), userRepo, weatherService: sunnyWeather);
        var sunnyRecs = await sunnyService.PredictAsync("u-weather", 5, new ItemFilter { WeatherAware = true });

        Assert.Equal("outdoor-mtb", sunnyRecs[0].Item.Id);
        Assert.Contains(sunnyRecs[0].Reasons, r => r.Contains("Great outdoor weather", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class StubWeatherService : IWeatherService
    {
        private readonly WeatherSnapshot? _snapshot;
        public StubWeatherService(WeatherSnapshot? snapshot) => _snapshot = snapshot;
        public Task<WeatherSnapshot?> GetCurrentWeatherAsync(GeoLocation location, CancellationToken cancellationToken = default)
            => Task.FromResult(_snapshot);
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;
        public FixedTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
    }

    private sealed class StubRatingScorer : IRatingScorer
    {
        private readonly IReadOnlyDictionary<string, float> _scores;

        public StubRatingScorer(IReadOnlyDictionary<string, float> scores) => _scores = scores;

        public bool IsModelLoaded => true;

        public IReadOnlyList<(string ItemId, float Score)> ScoreBatch(string userId, IEnumerable<string> itemIds) =>
            itemIds
                .Where(_scores.ContainsKey)
                .Select(id => (id, _scores[id]))
                .ToList();
    }
}
