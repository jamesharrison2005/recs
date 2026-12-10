using Recs.Domain.Enums;
using Recs.Seeder.Iom;

namespace Recs.Tests.Seeding;

public class IomItemMapperTests
{
    [Fact]
    public void Map_EventWithVenueOnly_ResolvesSportsGroundCoordinates_AndEnrichesTags()
    {
        var raw = new IomCatalogItem
        {
            ExternalId = "fc-iom-sat",
            Name = "FC Isle of Man Home Match",
            Type = "Event",
            Category = "Sports",
            PriceTier = "Budget",
            Venue = "The Bowl",
            Town = "Douglas",
            Tags = ["football", "spectator"],
            Description = "Saturday night match.",
            EventStart = new DateTimeOffset(2026, 12, 19, 18, 0, 0, TimeSpan.Zero),
            EventEnd = new DateTimeOffset(2026, 12, 19, 20, 0, 0, TimeSpan.Zero),
            SourceUrl = "https://fcisleofman.im"
        };

        var result = IomItemMapper.Map("iom-curated", raw);

        Assert.Null(result.SkipReason);
        Assert.NotNull(result.Item);
        Assert.Equal("iom-iom-curated-fc-iom-sat", result.Item!.Id);
        Assert.Equal(ItemType.Event, result.Item.Type);
        Assert.True(IomGeoLookup.IsWithinIsleOfMan(result.Item.Location.Latitude, result.Item.Location.Longitude));
        Assert.Contains("football", result.Item.Tags);
        Assert.Contains("douglas", result.Item.Tags);
        Assert.Contains("the bowl", result.Item.Tags);
    }

    [Fact]
    public void Map_OutsideIsleOfManBounds_SkipsItem()
    {
        var raw = new IomCatalogItem
        {
            ExternalId = "nashville-spot",
            Name = "Hattie B's",
            Type = "Restaurant",
            Category = "Soul Food",
            Latitude = 36.1514,
            Longitude = -86.7966
        };

        var result = IomItemMapper.Map("test", raw);

        Assert.Null(result.Item);
        Assert.Equal("OutsideIsleOfManBounds", result.SkipReason);
    }

    [Fact]
    public void Map_EventMissingStartOrInvertedEnd_SkipsItem()
    {
        var missingStart = new IomCatalogItem
        {
            ExternalId = "no-start",
            Name = "Missing Date Event",
            Type = "Event",
            Category = "Sports",
            Town = "Peel"
        };
        Assert.Equal("MissingEventStart", IomItemMapper.Map("test", missingStart).SkipReason);

        var inverted = new IomCatalogItem
        {
            ExternalId = "bad-range",
            Name = "Inverted Event",
            Type = "Event",
            Category = "Sports",
            Town = "Peel",
            EventStart = new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero),
            EventEnd = new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero)
        };
        Assert.Equal("EventEndBeforeStart", IomItemMapper.Map("test", inverted).SkipReason);
    }

    [Fact]
    public void ExpandRecurring_GeneratesUpcomingWeeklyInstancesWithinHorizon()
    {
        var doc = new IomRecurringDocument
        {
            Source = "iom-recurring",
            Events =
            [
                new IomRecurringEvent
                {
                    ExternalId = "nobles-parkrun",
                    Name = "Nobles Parkrun (5k)",
                    Category = "Sports",
                    PriceTier = "Free",
                    Venue = "Nobles Park",
                    Town = "Douglas",
                    Tags = ["running", "5k"],
                    DayOfWeek = "Saturday",
                    StartTimeUtc = "09:00",
                    DurationMinutes = 60
                }
            ]
        };

        // Thursday Dec 10, 2026 + 21 days -> 3 Saturdays: Dec 12, Dec 19, Dec 26
        var from = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var instances = IomItemMapper.ExpandRecurring(doc, from, horizonDays: 21);

        Assert.Equal(3, instances.Count);
        Assert.Equal("nobles-parkrun-2026-12-12", instances[0].ExternalId);
        Assert.Equal("nobles-parkrun-2026-12-19", instances[1].ExternalId);
        Assert.Equal("nobles-parkrun-2026-12-26", instances[2].ExternalId);
        Assert.All(instances, e =>
        {
            Assert.Equal("Event", e.Type);
            Assert.NotNull(e.EventStart);
            Assert.Equal(TimeSpan.FromMinutes(60), e.EventEnd - e.EventStart);
            Assert.Contains("recurring", e.Tags!);
        });
    }
}
