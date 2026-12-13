using Microsoft.EntityFrameworkCore;
using Recs.Domain.Enums;
using Recs.Seeder.Iom;

namespace Recs.Tests.Seeding;

public class IomVenueOverridesTests
{
    [Fact]
    public async Task ImportFilesAsync_AppliesOverridesByIdAndNameTown_AndPreventsReactivation()
    {
        using var db = new SqliteMigratedTestDatabase();
        var tempDir = Path.Combine(Path.GetTempPath(), $"recs-override-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var catalogPath = Path.Combine(tempDir, "venues.json");
            var overridesPath = Path.Combine(tempDir, "venue-overrides.json");

            await File.WriteAllTextAsync(catalogPath, """
                {
                  "source": "osm-overpass",
                  "items": [
                    {
                      "externalId": "way-419950956",
                      "name": "The Thirsty Pigeon",
                      "type": "Restaurant",
                      "category": "Pub",
                      "priceTier": "Moderate",
                      "town": "Douglas",
                      "tags": ["pub", "douglas"]
                    },
                    {
                      "externalId": "node-999999",
                      "name": "Bar George",
                      "type": "Restaurant",
                      "category": "Pub",
                      "priceTier": "Moderate",
                      "town": "Douglas",
                      "tags": ["pub", "douglas"]
                    },
                    {
                      "externalId": "node-12345",
                      "name": "The Creek Inn",
                      "type": "Restaurant",
                      "category": "Pub",
                      "priceTier": "Moderate",
                      "town": "Peel",
                      "tags": ["pub", "peel"]
                    }
                  ]
                }
                """);

            await File.WriteAllTextAsync(overridesPath, """
                {
                  "overrides": [
                    {
                      "itemId": "iom-osm-overpass-way-419950956",
                      "name": "The Thirsty Pigeon",
                      "town": "Douglas",
                      "isActive": false,
                      "reason": "Permanently closed"
                    },
                    {
                      "itemId": "iom-osm-overpass-way-813974471",
                      "name": "Bar George",
                      "town": "Douglas",
                      "isActive": false,
                      "reason": "Permanently closed (even when OSM ID changes)"
                    },
                    {
                      "name": "The Creek Inn",
                      "town": "Peel",
                      "category": "Seafood",
                      "addTags": ["harbour", "seafood"]
                    }
                  ]
                }
                """);

            using (var context = db.CreateContext())
            {
                var loader = new IomJsonDataLoader(context);
                var summary = await loader.ImportFilesAsync(
                    [catalogPath],
                    overrideFilePaths: [overridesPath]);

                Assert.Equal(3, summary.Inserted);
                Assert.Equal(3, summary.OverridesApplied);
                Assert.Equal(2, summary.Deactivated);
            }

            // Re-run import WITHOUT overrides file — manually closed venues must remain inactive.
            using (var context = db.CreateContext())
            {
                var loader = new IomJsonDataLoader(context);
                var secondRun = await loader.ImportFilesAsync([catalogPath]);
                Assert.Equal(3, secondRun.Updated);
            }

            using (var verify = db.CreateContext())
            {
                var items = await verify.Items.ToListAsync();
                var pigeon = items.Single(i => i.Name == "The Thirsty Pigeon");
                var barGeorge = items.Single(i => i.Name == "Bar George");
                var creek = items.Single(i => i.Name == "The Creek Inn");

                Assert.False(pigeon.IsActive);
                Assert.False(barGeorge.IsActive);
                Assert.True(creek.IsActive);
            }

            // Re-run WITH overrides -> metadata enrichment applies cleanly.
            using (var context = db.CreateContext())
            {
                var loader = new IomJsonDataLoader(context);
                await loader.ImportFilesAsync([catalogPath], overrideFilePaths: [overridesPath]);
            }

            using (var verify = db.CreateContext())
            {
                var creek = await verify.Items.SingleAsync(i => i.Name == "The Creek Inn");
                Assert.Equal("Seafood", creek.Category);
                Assert.Contains("harbour", creek.Tags);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void IomItemMapper_MapsActivityItemType()
    {
        var raw = new IomCatalogItem
        {
            ExternalId = "south-barrule-mtb",
            Name = "South Barrule Mountain Bike Trails",
            Type = "Activity",
            Category = "Cycling",
            PriceTier = "Free",
            Venue = "South Barrule Plantation",
            Town = "Foxdale",
            Tags = ["cycling", "mtb", "outdoor"]
        };

        var mapped = IomItemMapper.Map("iom-curated-activities", raw);
        Assert.NotNull(mapped.Item);
        Assert.Equal(ItemType.Activity, mapped.Item!.Type);
        Assert.Equal("Cycling", mapped.Item.Category);
        Assert.Contains("cycling", mapped.Item.Tags);
        Assert.Contains("foxdale", mapped.Item.Tags);
    }

    [Fact]
    public void OverrideApplier_ClearsOrReplacesStaleSourceUrls_WhilePreservingDescription()
    {
        var pub = IomItemMapper.Map("osm-overpass", new IomCatalogItem
        {
            ExternalId = "way-79143093",
            Name = "The British",
            Type = "Restaurant",
            Category = "Pub",
            Town = "Douglas",
            Description = "North Quay",
            SourceUrl = "https://pubsandbars.im/venue/the-british-embassy-room/"
        }).Item!;

        var hotel = IomItemMapper.Map("osm-overpass", new IomCatalogItem
        {
            ExternalId = "way-1126198608",
            Name = "Shore Hotel",
            Type = "Restaurant",
            Category = "Pub",
            Town = "Laxey",
            Description = "Old Laxey",
            SourceUrl = "http://www.shorehotel.im"
        }).Item!;

        var items = new Dictionary<string, Recs.Domain.Entities.Item>(StringComparer.OrdinalIgnoreCase)
        {
            [pub.Id] = pub,
            [hotel.Id] = hotel
        };

        var doc = new IomVenueOverridesDocument
        {
            Overrides =
            [
                new IomVenueOverride { ItemId = pub.Id, ClearSourceUrl = true },
                new IomVenueOverride { ItemId = hotel.Id, SourceUrl = "https://shorehotellaxey.im" }
            ]
        };

        var result = IomVenueOverrideApplier.Apply(doc, items);

        Assert.Equal(2, result.MatchedItems);
        Assert.Equal(0, result.DeactivatedItems);
        Assert.DoesNotContain("More info:", pub.Description!);
        Assert.Contains("North Quay", pub.Description!);
        Assert.Contains("More info: https://shorehotellaxey.im", hotel.Description!);
        Assert.DoesNotContain("shorehotel.im |", hotel.Description!);
    }
}
