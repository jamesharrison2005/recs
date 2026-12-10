using Recs.Application.Services;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;
using Recs.Infrastructure.Persistence.Repositories;
using Recs.ML.ColdStart;
using Recs.Tests.Infrastructure;

namespace Recs.Tests.ML;

public class PopularityFallthroughProviderTests
{
    [Fact]
    public async Task GetPopularityFallbackAsync_RanksByWeightedScore_NotRawAverage()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        var geo = new GeoLocation(54.15, -4.48);
        context.Items.AddRange(
            Item.CreateRestaurant("one-five-star", "Single Review", "Cafe", PriceTier.Budget, geo),
            Item.CreateRestaurant("many-four-point-five", "Popular Favorite", "Cafe", PriceTier.Moderate, geo));

        context.Users.AddRange(
            new User("u1", "u1"),
            new User("u2", "u2"),
            new User("u3", "u3"),
            new User("u4", "u4"));

        // one-five-star: 5.0 * ln(2) = 3.466
        // many-four-point-five: 4.5 * ln(5) = 7.242
        context.Ratings.AddRange(
            new Rating("r1", "u1", "one-five-star", 5.0f),
            new Rating("r2", "u1", "many-four-point-five", 4.5f),
            new Rating("r3", "u2", "many-four-point-five", 4.5f),
            new Rating("r4", "u3", "many-four-point-five", 4.5f),
            new Rating("r5", "u4", "many-four-point-five", 4.5f));
        context.SaveChanges();

        var provider = new PopularityFallthroughProvider(new RatingRepository(context));
        var results = await provider.GetPopularityFallbackAsync(10);

        Assert.Equal(2, results.Count);
        Assert.Equal("many-four-point-five", results[0].ItemId);
        Assert.Equal("one-five-star", results[1].ItemId);
        Assert.True(results[0].Score > results[1].Score);
    }

    [Fact]
    public async Task GetPopularityFallbackAsync_UsesCache_AndRefreshesAfterInvalidate()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        var geo = new GeoLocation(54.15, -4.48);
        context.Items.AddRange(
            Item.CreateRestaurant("item-1", "First", "Cafe", PriceTier.Budget, geo),
            Item.CreateRestaurant("item-2", "Second", "Cafe", PriceTier.Budget, geo));
        context.Users.AddRange(new User("u1", "u1"), new User("u2", "u2"), new User("u3", "u3"));
        context.Ratings.Add(new Rating("r1", "u1", "item-1", 4.0f));
        context.SaveChanges();

        var cache = new InMemoryPopularityCache();
        var provider = new PopularityFallthroughProvider(new RatingRepository(context), cache);

        var initial = await provider.GetPopularityFallbackAsync(10);
        Assert.Single(initial);
        Assert.Equal("item-1", initial[0].ItemId);

        // Add higher-weighted ratings for item-2 without invalidating cache yet.
        context.Ratings.AddRange(
            new Rating("r2", "u1", "item-2", 5.0f),
            new Rating("r3", "u2", "item-2", 5.0f),
            new Rating("r4", "u3", "item-2", 5.0f));
        context.SaveChanges();

        var cached = await provider.GetPopularityFallbackAsync(10);
        Assert.Single(cached);

        cache.Invalidate();

        var refreshed = await provider.GetPopularityFallbackAsync(10);
        Assert.Equal(2, refreshed.Count);
        Assert.Equal("item-2", refreshed[0].ItemId);
    }
}
