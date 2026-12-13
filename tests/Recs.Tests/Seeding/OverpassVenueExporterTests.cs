using Recs.Seeder.Iom;

namespace Recs.Tests.Seeding;

public class OverpassVenueExporterTests
{
    [Fact]
    public void ParseOverpassJson_ParsesNodesAndWays_SplitsCuisines_AndFiltersInvalidEntries()
    {
        const string sampleOverpass = """
            {
              "elements": [
                {
                  "type": "node",
                  "id": 1001,
                  "lat": 54.1489,
                  "lon": -4.4776,
                  "tags": {
                    "name": "Little Fish Cafe",
                    "amenity": "restaurant",
                    "cuisine": "seafood;british",
                    "addr:city": "Douglas",
                    "addr:street": "North Quay",
                    "website": "https://littlefishcafe.im"
                  }
                },
                {
                  "type": "way",
                  "id": 2002,
                  "center": { "lat": 54.2238, "lon": -4.6952 },
                  "tags": {
                    "name": "The Creek Inn",
                    "amenity": "pub",
                    "addr:town": "Peel"
                  }
                },
                {
                  "type": "node",
                  "id": 3003,
                  "lat": 54.15,
                  "lon": -4.48,
                  "tags": {
                    "amenity": "cafe"
                  }
                },
                {
                  "type": "node",
                  "id": 4004,
                  "lat": 51.5072,
                  "lon": -0.1276,
                  "tags": {
                    "name": "London Pub",
                    "amenity": "pub"
                  }
                }
              ]
            }
            """;

        var doc = OverpassVenueExporter.ParseOverpassJson(sampleOverpass);

        Assert.Equal("osm-overpass", doc.Source);
        Assert.Equal(2, doc.Items.Count);

        var fish = doc.Items.Single(i => i.ExternalId == "node-1001");
        Assert.Equal("Little Fish Cafe", fish.Name);
        Assert.Equal("Seafood", fish.Category);
        Assert.Equal("Douglas", fish.Town);
        Assert.Contains("seafood", fish.Tags!);
        Assert.Contains("british", fish.Tags!);
        Assert.Contains("restaurant", fish.Tags!);

        var creek = doc.Items.Single(i => i.ExternalId == "way-2002");
        Assert.Equal("The Creek Inn", creek.Name);
        Assert.Equal("Pub", creek.Category);
        Assert.Equal("Peel", creek.Town);
        Assert.Equal("Moderate", creek.PriceTier);
        Assert.Equal(54.2238, creek.Latitude);
    }

    [Fact]
    public void ParseOverpassJson_InfersNearestTownAndBudgetPriceTierForCafes()
    {
        const string sample = """
            {
              "elements": [
                {
                  "type": "node",
                  "id": 5001,
                  "lat": 54.0846,
                  "lon": -4.7564,
                  "tags": {
                    "name": "Bay Coffee",
                    "amenity": "cafe"
                  }
                }
              ]
            }
            """;

        var doc = OverpassVenueExporter.ParseOverpassJson(sample);

        Assert.Single(doc.Items);
        Assert.Equal("Port Erin", doc.Items[0].Town);
        Assert.Equal("Budget", doc.Items[0].PriceTier);
        Assert.Contains("port erin", doc.Items[0].Tags!);
    }

    [Fact]
    public void ParseOverpassJson_FiltersClosedDisusedAndExpiredVenues()
    {
        const string sample = """
            {
              "elements": [
                {
                  "type": "node",
                  "id": 6001,
                  "lat": 54.1523,
                  "lon": -4.4861,
                  "tags": { "name": "Disused Pub", "amenity": "pub", "disused": "yes" }
                },
                {
                  "type": "way",
                  "id": 6002,
                  "center": { "lat": 54.1523, "lon": -4.4861 },
                  "tags": { "name": "Off Hours Bar", "amenity": "bar", "opening_hours": "off" }
                },
                {
                  "type": "node",
                  "id": 6003,
                  "lat": 54.1523,
                  "lon": -4.4861,
                  "tags": { "name": "Old Bistro", "amenity": "restaurant", "end_date": "2024-06-01" }
                },
                {
                  "type": "node",
                  "id": 6004,
                  "lat": 54.1523,
                  "lon": -4.4861,
                  "tags": { "name": "Shut Down Tavern", "amenity": "pub", "note": "Permanently closed in 2025" }
                },
                {
                  "type": "node",
                  "id": 6005,
                  "lat": 54.1523,
                  "lon": -4.4861,
                  "tags": { "name": "New Coffee Roasters", "amenity": "cafe", "was:amenity": "pub" }
                }
              ]
            }
            """;

        var fixedNow = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        var doc = OverpassVenueExporter.ParseOverpassJson(sample, fixedNow);

        // Only the active reopened cafe should survive; closed/disused venues must be excluded.
        Assert.Single(doc.Items);
        Assert.Equal("New Coffee Roasters", doc.Items[0].Name);
    }

    [Fact]
    public void ParseOverpassActivitiesJson_MapsLeisureTourismAndSports_AndSkipsPrivateOrClosed()
    {
        const string sample = """
            {
              "elements": [
                {
                  "type": "way",
                  "id": 7001,
                  "center": { "lat": 54.1473, "lon": -4.4999 },
                  "tags": { "name": "National Sports Centre", "leisure": "sports_centre", "sport": "swimming;cycling" }
                },
                {
                  "type": "way",
                  "id": 7002,
                  "center": { "lat": 54.0849, "lon": -4.7574 },
                  "tags": { "name": "Rowany Golf Club", "leisure": "golf_course" }
                },
                {
                  "type": "node",
                  "id": 7003,
                  "lat": 54.1547,
                  "lon": -4.4847,
                  "tags": { "name": "Manx Museum", "tourism": "museum", "fee": "no" }
                },
                {
                  "type": "node",
                  "id": 7004,
                  "lat": 54.2223,
                  "lon": -4.6962,
                  "tags": { "name": "Peel Marina", "leisure": "marina" }
                },
                {
                  "type": "node",
                  "id": 7005,
                  "lat": 54.1523,
                  "lon": -4.4861,
                  "tags": { "name": "Private Pool", "leisure": "swimming_pool", "access": "private" }
                },
                {
                  "type": "node",
                  "id": 7006,
                  "lat": 54.1523,
                  "lon": -4.4861,
                  "tags": { "name": "Closed Gym", "leisure": "fitness_centre", "disused": "yes" }
                }
              ]
            }
            """;

        var doc = OverpassVenueExporter.ParseOverpassActivitiesJson(sample);

        Assert.Equal("osm-activities", doc.Source);
        Assert.Equal(4, doc.Items.Count);
        Assert.All(doc.Items, i => Assert.Equal("Activity", i.Type));

        var nsc = doc.Items.Single(i => i.ExternalId == "way-7001");
        Assert.Equal("Cycling", nsc.Category);
        Assert.Contains("cycling", nsc.Tags!);

        var golf = doc.Items.Single(i => i.ExternalId == "way-7002");
        Assert.Equal("Golf", golf.Category);
        Assert.Equal("Moderate", golf.PriceTier);

        var museum = doc.Items.Single(i => i.ExternalId == "node-7003");
        Assert.Equal("Heritage & Museums", museum.Category);
        Assert.Equal("Free", museum.PriceTier);
        Assert.Contains("free-entry", museum.Tags!);

        var marina = doc.Items.Single(i => i.ExternalId == "node-7004");
        Assert.Equal("Watersports", marina.Category);
    }

    [Fact]
    public void ParseOverpassJson_DeduplicatesSameBuildingNodeAndWay_WhileKeepingDistinctBranches()
    {
        const string sample = """
            {
              "elements": [
                {
                  "type": "node",
                  "id": 8001,
                  "lat": 54.2223,
                  "lon": -4.6962,
                  "tags": { "name": "Roots by the Sea", "amenity": "cafe", "addr:town": "Peel" }
                },
                {
                  "type": "way",
                  "id": 8002,
                  "center": { "lat": 54.2224, "lon": -4.6963 },
                  "tags": { "name": "Roots by the Sea", "amenity": "cafe", "addr:town": "Peel", "website": "https://rootshq.co.uk" }
                },
                {
                  "type": "node",
                  "id": 8003,
                  "lat": 54.1523,
                  "lon": -4.4861,
                  "tags": { "name": "Costa", "amenity": "cafe", "addr:city": "Douglas" }
                },
                {
                  "type": "node",
                  "id": 8004,
                  "lat": 54.1580,
                  "lon": -4.4790,
                  "tags": { "name": "Costa", "amenity": "cafe", "addr:city": "Douglas" }
                }
              ]
            }
            """;

        var doc = OverpassVenueExporter.ParseOverpassJson(sample);

        // Two Roots entries ~15m apart collapse to the richer way-8002; two Costa branches ~800m apart both stay.
        Assert.Equal(3, doc.Items.Count);
        var roots = Assert.Single(doc.Items, i => i.Name == "Roots by the Sea");
        Assert.Equal("way-8002", roots.ExternalId);
        Assert.Equal(2, doc.Items.Count(i => i.Name == "Costa"));
    }
}
