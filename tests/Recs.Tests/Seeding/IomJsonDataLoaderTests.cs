using Microsoft.EntityFrameworkCore;
using Recs.Domain.Enums;
using Recs.Seeder.Iom;

namespace Recs.Tests.Seeding;

public class IomJsonDataLoaderTests
{
    [Fact]
    public async Task ImportFilesAsync_InsertsAndUpsertsIdempotently_IncludingRecurringEvents()
    {
        using var db = new SqliteMigratedTestDatabase();
        var tempDir = Path.Combine(Path.GetTempPath(), $"recs-iom-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var catalogPath = Path.Combine(tempDir, "catalog.json");
            var recurringPath = Path.Combine(tempDir, "recurring.json");

            await File.WriteAllTextAsync(catalogPath, """
                {
                  "source": "iom-test",
                  "items": [
                    {
                      "externalId": "creek-peel",
                      "name": "The Creek Inn",
                      "type": "Restaurant",
                      "category": "Pub",
                      "priceTier": "Moderate",
                      "town": "Peel",
                      "tags": ["seafood", "pub"]
                    },
                    {
                      "externalId": "fc-iom-1",
                      "name": "FC Isle of Man vs Bury",
                      "type": "Event",
                      "category": "Sports",
                      "priceTier": "Budget",
                      "venue": "The Bowl",
                      "town": "Douglas",
                      "eventStart": "2026-12-19T18:00:00Z",
                      "eventEnd": "2026-12-19T20:00:00Z"
                    }
                  ]
                }
                """);

            await File.WriteAllTextAsync(recurringPath, """
                {
                  "source": "iom-recurring",
                  "events": [
                    {
                      "externalId": "nobles-parkrun",
                      "name": "Nobles Parkrun",
                      "category": "Sports",
                      "priceTier": "Free",
                      "venue": "Nobles Park",
                      "town": "Douglas",
                      "dayOfWeek": "Saturday",
                      "startTimeUtc": "09:00",
                      "durationMinutes": 60
                    }
                  ]
                }
                """);

            var fixedNow = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
            var timeProvider = new FixedTimeProvider(fixedNow);

            using (var context = db.CreateContext())
            {
                var loader = new IomJsonDataLoader(context, timeProvider);
                var firstRun = await loader.ImportFilesAsync([catalogPath], [recurringPath], horizonDays: 14);

                Assert.Equal(2, firstRun.FilesProcessed);
                Assert.Equal(4, firstRun.Inserted); // 2 catalog + 2 Saturdays (Dec 12 & Dec 19)
                Assert.Equal(0, firstRun.Updated);
                Assert.Equal(0, firstRun.Skipped);
            }

            // Modify the venue name and re-run -> should update in place, zero new inserts.
            await File.WriteAllTextAsync(catalogPath, """
                {
                  "source": "iom-test",
                  "items": [
                    {
                      "externalId": "creek-peel",
                      "name": "The Creek Inn (Updated)",
                      "type": "Restaurant",
                      "category": "Pub",
                      "priceTier": "Moderate",
                      "town": "Peel",
                      "tags": ["seafood", "pub", "harbour"]
                    },
                    {
                      "externalId": "fc-iom-1",
                      "name": "FC Isle of Man vs Bury",
                      "type": "Event",
                      "category": "Sports",
                      "priceTier": "Budget",
                      "venue": "The Bowl",
                      "town": "Douglas",
                      "eventStart": "2026-12-19T18:00:00Z",
                      "eventEnd": "2026-12-19T20:00:00Z"
                    }
                  ]
                }
                """);

            using (var context = db.CreateContext())
            {
                var loader = new IomJsonDataLoader(context, timeProvider);
                var secondRun = await loader.ImportFilesAsync([catalogPath], [recurringPath], horizonDays: 14);

                Assert.Equal(0, secondRun.Inserted);
                Assert.Equal(4, secondRun.Updated);
            }

            using (var verifyContext = db.CreateContext())
            {
                var items = await verifyContext.Items.ToListAsync();
                Assert.Equal(4, items.Count);
                var pub = items.Single(i => i.Id == "iom-iom-test-creek-peel");
                Assert.Equal("The Creek Inn (Updated)", pub.Name);
                Assert.Contains("harbour", pub.Tags);
                Assert.Equal(3, items.Count(i => i.Type == ItemType.Event));
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;
        public FixedTimeProvider(DateTimeOffset now) => _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
