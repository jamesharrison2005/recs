using Microsoft.EntityFrameworkCore;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;
using Recs.Infrastructure.Persistence.Repositories;
using Recs.ML.Training;
using Recs.Seeder.Iom;

namespace Recs.Tests.Seeding;

public class IomPersonaRatingSeederTests
{
    [Fact]
    public async Task SeedAsync_CreatesDeterministicPersonasAndRatings_Idempotently_AndTrainsHybridModel()
    {
        using var db = new SqliteMigratedTestDatabase();

        // Populate a representative mini Isle of Man catalog covering multiple categories.
        using (var seedCatalog = db.CreateContext())
        {
            var douglas = new GeoLocation(54.1523, -4.4861);
            var peel = new GeoLocation(54.2219, -4.6910);

            for (int i = 1; i <= 5; i++)
            {
                seedCatalog.Items.Add(Item.CreateActivity($"iom-cycle-{i}", $"MTB Trail {i}", "Cycling", PriceTier.Free, douglas, tags: ["cycling", "mtb", "outdoor"]));
                seedCatalog.Items.Add(Item.CreateRestaurant($"iom-seafood-{i}", $"Seafood Bistro {i}", "Seafood", PriceTier.Moderate, peel, tags: ["seafood", "restaurant"]));
                seedCatalog.Items.Add(Item.CreateRestaurant($"iom-pub-{i}", $"Harbour Pub {i}", "Pub", PriceTier.Moderate, douglas, tags: ["pub", "live-music"]));
                seedCatalog.Items.Add(Item.CreateActivity($"iom-museum-{i}", $"Manx Museum Site {i}", "Heritage & Museums", PriceTier.Budget, douglas, tags: ["heritage", "arts", "indoor"]));
                seedCatalog.Items.Add(Item.CreateRestaurant($"iom-fast-{i}", $"Fast Burgers {i}", "Fast Food", PriceTier.Budget, douglas, tags: ["fast-food"]));
                seedCatalog.Items.Add(Item.CreateActivity($"iom-walk-{i}", $"Coastal Path {i}", "Outdoor & Walking", PriceTier.Free, peel, tags: ["walking", "outdoor", "coastal"]));
            }

            await seedCatalog.SaveChangesAsync();
        }

        // First run: inserts 6 archetypes * 4 users = 24 users and preference-aligned ratings.
        using (var ctx = db.CreateContext())
        {
            var seeder = new IomPersonaRatingSeeder(ctx);
            var first = await seeder.SeedAsync(usersPerArchetype: 4, ratingsPerUser: 14, randomSeed: 42);

            Assert.Equal(30, first.ActiveCatalogItems);
            Assert.Equal(24, first.UsersInserted);
            Assert.True(first.RatingsInserted >= 240);
        }

        // Second run: completely idempotent (0 new users, 0 new ratings).
        using (var ctx = db.CreateContext())
        {
            var seeder = new IomPersonaRatingSeeder(ctx);
            var second = await seeder.SeedAsync(usersPerArchetype: 4, ratingsPerUser: 14, randomSeed: 42);

            Assert.Equal(0, second.UsersInserted);
            Assert.Equal(24, second.UsersExisting);
            Assert.Equal(0, second.RatingsInserted);
            Assert.True(second.RatingsSkipped >= 240);
        }

        // Verify seeded ratings have real archetype signal (cyclists rate Cycling higher than Fast Food).
        var tempModelPath = Path.Combine(Path.GetTempPath(), $"recs-iom-test-model-{Guid.NewGuid():N}.zip");
        try
        {
            using var verifyCtx = db.CreateContext();
            var cyclistRatings = await verifyCtx.Ratings
                .Where(r => r.UserId.StartsWith("iom-cyclist-"))
                .ToListAsync();

            var cyclingAvg = cyclistRatings.Where(r => r.ItemId.StartsWith("iom-cycle-")).Average(r => r.Score);
            var fastFoodAvg = cyclistRatings.Where(r => r.ItemId.StartsWith("iom-fast-")).Average(r => r.Score);
            Assert.True(cyclingAvg > fastFoodAvg + 1.5f, $"Expected cycling avg ({cyclingAvg:F2}) >> fast food avg ({fastFoodAvg:F2}).");

            // Confirm Recs.ML Pipeline trains cleanly on the seeded Isle of Man ratings.
            var pipeline = new Pipeline(new RatingRepository(verifyCtx), tempModelPath);
            var artifacts = await pipeline.TrainAsync();
            Assert.True(File.Exists(tempModelPath));
            Assert.NotEmpty(artifacts.TrainEntries);
            Assert.NotEmpty(artifacts.TestEntries);
        }
        finally
        {
            if (File.Exists(tempModelPath))
                File.Delete(tempModelPath);
        }
    }
}
