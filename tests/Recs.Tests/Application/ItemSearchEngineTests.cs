using Recs.Application.Services;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;
using Xunit;

namespace Recs.Tests.Application;

public class ItemSearchEngineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly GeoLocation Douglas = new(54.1523, -4.4861);
    private static readonly GeoLocation Peel = new(54.2219, -4.6910);

    [Fact]
    public void Search_Hockey_RanksUpcomingHockeyEventsAboveDescriptionOnlyAndPastEvents()
    {
        var items = new[]
        {
            Item.CreateEvent(
                id: "past-hockey",
                name: "Autumn Hockey Cup",
                category: "Sports",
                priceTier: PriceTier.Free,
                location: Douglas,
                eventStart: Now.AddDays(-10),
                eventEnd: Now.AddDays(-10).AddHours(2),
                tags: ["hockey", "sports"]),
            Item.CreateActivity(
                id: "desc-only",
                name: "NSC Multi-Sport Astro",
                category: "Sports",
                priceTier: PriceTier.Budget,
                location: Douglas,
                tags: ["sports"],
                description: "Floodlit pitch used for local hockey training and football."),
            Item.CreateEvent(
                id: "upcoming-hockey",
                name: "Manx Hockey Association Saturday Fixtures — NSC",
                category: "Sports",
                priceTier: PriceTier.Free,
                location: Douglas,
                eventStart: Now.AddDays(3),
                eventEnd: Now.AddDays(3).AddHours(3),
                tags: ["hockey", "sports", "douglas"])
        };

        var results = ItemSearchEngine.Search(items, "hockey", Now, Douglas);

        Assert.Equal(3, results.Count);
        Assert.Equal("upcoming-hockey", results[0].Item.Id);
        Assert.Equal("desc-only", results[1].Item.Id);
        Assert.Equal("past-hockey", results[2].Item.Id);
    }

    [Fact]
    public void Search_MultiWordQuery_MatchesAcrossNameTagsAndDescription()
    {
        var items = new[]
        {
            Item.CreateEvent(
                id: "peel-hockey",
                name: "Manx Hockey Association Saturday Fixtures — QEII",
                category: "Sports",
                priceTier: PriceTier.Free,
                location: Peel,
                eventStart: Now.AddDays(3),
                tags: ["hockey", "peel"],
                description: "Saturday fixtures in Peel (Valkyrs HC)."),
            Item.CreateEvent(
                id: "douglas-hockey",
                name: "Manx Hockey Association Saturday Fixtures — NSC",
                category: "Sports",
                priceTier: PriceTier.Free,
                location: Douglas,
                eventStart: Now.AddDays(3),
                tags: ["hockey", "douglas"],
                description: "Saturday fixtures in Douglas.")
        };

        var results = ItemSearchEngine.Search(items, "hockey peel", Now);

        Assert.Single(results);
        Assert.Equal("peel-hockey", results[0].Item.Id);
    }

    [Fact]
    public void Search_HandlesPluralsAndVenueTypeAlias()
    {
        var items = new[]
        {
            Item.CreateRestaurant(
                id: "pub-1",
                name: "The Creek Inn",
                category: "Pub",
                priceTier: PriceTier.Moderate,
                location: Peel,
                tags: ["pub", "seafood"]),
            Item.CreateEvent(
                id: "ev-1",
                name: "Peel Harbour Live Music",
                category: "Live Music",
                priceTier: PriceTier.Free,
                location: Peel,
                eventStart: Now.AddDays(2),
                tags: ["music", "peel"])
        };

        var pubs = ItemSearchEngine.Search(items, "pubs", Now);
        Assert.Single(pubs);
        Assert.Equal("pub-1", pubs[0].Item.Id);

        var venues = ItemSearchEngine.Search(items, "venues", Now);
        Assert.Single(venues);
        Assert.Equal("pub-1", venues[0].Item.Id);
    }
}
