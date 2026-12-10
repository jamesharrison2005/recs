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
        Assert.Equal(54.2238, creek.Latitude);
    }
}
