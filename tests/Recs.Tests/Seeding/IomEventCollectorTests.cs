using System.Net;
using System.Text;
using Recs.Domain.ValueObjects;
using Recs.Seeder.Iom;
using Recs.Seeder.Iom.Collectors;

namespace Recs.Tests.Seeding;

public class IomEventCollectorTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IcalEventExtractor_UnfoldsLines_ParsesUtcAndDates_AndExtractsMetadata()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "VERSION:2.0\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:mha-match-1\r\n" +
            "SUMMARY:Manx Hockey Premier\\, Men's\r\n" +
            "  Division\r\n" +
            "DTSTART:20261212T140000Z\r\n" +
            "DTEND:20261212T153000Z\r\n" +
            "LOCATION:NSC\r\n" +
            "CATEGORIES:Hockey,Grassroots\r\n" +
            "DESCRIPTION:Weekend league\\nfixture\r\n" +
            "GEO:54.1473;-4.4999\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var source = new IomEventSource
        {
            Id = "mha",
            Name = "Manx Hockey",
            Url = "https://mha.org.im/cal.ics",
            Strategy = "ical",
            DefaultCategory = "Sports",
            DefaultTown = "Douglas",
            DefaultTags = ["spectator"]
        };

        var items = IcalEventExtractor.Extract(ics, source);

        Assert.Single(items);
        var ev = items[0];
        Assert.Equal("mha-match-1", ev.ExternalId);
        Assert.Equal("Manx Hockey Premier, Men's Division", ev.Name);
        Assert.Equal("NSC", ev.Venue);
        Assert.Equal(54.1473, ev.Latitude);
        Assert.Equal(-4.4999, ev.Longitude);
        Assert.Contains("hockey", ev.Tags!);
        Assert.Contains("spectator", ev.Tags!);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 14, 0, 0, TimeSpan.Zero), ev.EventStart);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 15, 30, 0, TimeSpan.Zero), ev.EventEnd);
    }

    [Fact]
    public void JsonLdEventExtractor_ParsesSingleAndGraphEvents_AndSkipsMalformedBlocks()
    {
        const string html = """
            <html><head>
            <script type="application/ld+json">{ invalid json here </script>
            <script type="application/ld+json">
            {
              "@context": "https://schema.org",
              "@graph": [
                {
                  "@type": "SportsEvent",
                  "name": "FC Isle of Man &amp; Friends Cup",
                  "startDate": "2026-12-19T18:00:00Z",
                  "endDate": "2026-12-19T20:00:00Z",
                  "description": "<p>Under the lights at The Bowl.</p>",
                  "location": {
                    "@type": "Place",
                    "name": "The Bowl",
                    "address": { "addressLocality": "Douglas" },
                    "geo": { "latitude": 54.1476, "longitude": -4.4995 }
                  },
                  "offers": { "price": "10.00" }
                },
                {
                  "@type": "MusicEvent",
                  "name": "Peel Trad Session",
                  "startDate": "2026-12-20T19:30:00Z",
                  "isAccessibleForFree": true,
                  "location": "Peel Centenary Centre"
                }
              ]
            }
            </script>
            </head></html>
            """;

        var source = new IomEventSource
        {
            Id = "visitiom",
            Name = "Visit IOM",
            Url = "https://visitisleofman.com/whats-on",
            Strategy = "json-ld",
            DefaultCategory = "Event",
            DefaultTown = "Douglas"
        };

        var items = JsonLdEventExtractor.Extract(html, source);

        Assert.Equal(2, items.Count);

        var match = items[0];
        Assert.Equal("FC Isle of Man & Friends Cup", match.Name);
        Assert.Equal("Sports", match.Category);
        Assert.Equal("Budget", match.PriceTier);
        Assert.Equal("Under the lights at The Bowl.", match.Description);
        Assert.Equal(54.1476, match.Latitude);
        Assert.Contains("sports", match.Tags!);

        var music = items[1];
        Assert.Equal("Live Music", music.Category);
        Assert.Equal("Free", music.PriceTier);
        Assert.Equal("Peel Centenary Centre", music.Venue);
        Assert.Contains("free-entry", music.Tags!);
    }

    [Fact]
    public void WpTribeEventExtractor_ParsesEventsCalendarJson()
    {
        const string wpJson = """
            {
              "events": [
                {
                  "id": 42,
                  "title": "Manx Fell Runners &#8211; Winter Race",
                  "description": "<p>Tough western hills race.</p>",
                  "url": "https://manxfellrunners.org/event/winter-race/",
                  "utc_start_date": "2026-12-13 10:00:00",
                  "utc_end_date": "2026-12-13 13:00:00",
                  "cost": "£8",
                  "venue": {
                    "venue": "Peel",
                    "city": "Peel",
                    "geo_lat": 54.2219,
                    "geo_lng": -4.6910
                  },
                  "categories": [{ "name": "Fell Running" }]
                }
              ]
            }
            """;

        var source = new IomEventSource
        {
            Id = "mfr",
            Name = "Manx Fell Runners",
            Url = "https://manxfellrunners.org/wp-json/tribe/events/v1/events",
            Strategy = "wp-json",
            DefaultCategory = "Sports",
            DefaultTags = ["running"]
        };

        var items = WpTribeEventExtractor.Extract(wpJson, source);

        Assert.Single(items);
        Assert.Equal("42", items[0].ExternalId);
        Assert.Equal("Manx Fell Runners – Winter Race", items[0].Name);
        Assert.Equal("Budget", items[0].PriceTier);
        Assert.Equal(54.2219, items[0].Latitude);
        Assert.Contains("fell running", items[0].Tags!);
        Assert.Contains("running", items[0].Tags!);
    }

    [Fact]
    public void EventDeduplicator_MergesDuplicates_EnrichesFromVenues_AndDropsPastEvents()
    {
        var knownVenues = new Dictionary<string, GeoLocation>(StringComparer.OrdinalIgnoreCase)
        {
            ["The Creek Inn"] = new(54.2238, -4.6952)
        };

        var raw = new List<IomCatalogItem>
        {
            // Past event -> dropped
            new()
            {
                ExternalId = "old-1",
                Name = "Past Gig",
                Type = "Event",
                Category = "Live Music",
                Town = "Douglas",
                EventStart = FixedNow.AddDays(-3),
                EventEnd = FixedNow.AddDays(-3).AddHours(2)
            },
            // Source A: missing coordinates, short description
            new()
            {
                ExternalId = "a-1",
                Name = "FC Isle of Man Home Match!",
                Type = "Event",
                Category = "Event",
                Venue = "The Bowl",
                Town = "Douglas",
                Tags = ["visitiom"],
                Description = "Match night",
                EventStart = FixedNow.AddDays(5)
            },
            // Source B: same event on same day in Douglas with exact coords + sports tags + longer desc
            new()
            {
                ExternalId = "b-1",
                Name = "FC Isle of Man Home Match",
                Type = "Event",
                Category = "Sports",
                Latitude = 54.1476,
                Longitude = -4.4995,
                Venue = "The Bowl",
                Town = "Douglas",
                Tags = ["football", "spectator"],
                Description = "Full NWCFL home fixture under the floodlights at The Bowl.",
                EventStart = FixedNow.AddDays(5),
                EventEnd = FixedNow.AddDays(5).AddHours(2)
            },
            // Event at known OSM venue -> enriched from knownVenues lookup
            new()
            {
                ExternalId = "c-1",
                Name = "Harbour Quiz Night",
                Type = "Event",
                Category = "Social",
                Venue = "The Creek Inn",
                Town = "Peel",
                EventStart = FixedNow.AddDays(2)
            }
        };

        var processed = EventDeduplicatorAndEnricher.Process(raw, knownVenues, FixedNow);

        Assert.Equal(2, processed.Count);

        var quiz = processed.Single(e => e.Name == "Harbour Quiz Night");
        Assert.Equal(54.2238, quiz.Latitude);
        Assert.Equal(-4.6952, quiz.Longitude);

        var match = processed.Single(e => e.Name.StartsWith("FC Isle of Man"));
        Assert.Equal("Sports", match.Category);
        Assert.Equal(54.1476, match.Latitude);
        Assert.Contains("football", match.Tags!);
        Assert.Contains("visitiom", match.Tags!);
        Assert.Contains("floodlights", match.Description!);
        Assert.NotNull(match.EventEnd);
    }

    [Fact]
    public async Task IomEventCollector_RespectsRobotsTxt_IsolatesErrors_AndWritesCanonicalJson()
    {
        var routes = new Dictionary<string, (HttpStatusCode Status, string Body)>(StringComparer.OrdinalIgnoreCase)
        {
            ["https://blocked.im/robots.txt"] = (HttpStatusCode.OK, "User-agent: *\nDisallow: /private/"),
            ["https://club.im/robots.txt"] = (HttpStatusCode.OK, "User-agent: *\nAllow: /"),
            ["https://club.im/feed.ics"] = (HttpStatusCode.OK,
                "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:e1\r\nSUMMARY:Club Run\r\nDTSTART:20261215T180000Z\r\nDTEND:20261215T193000Z\r\nLOCATION:Nobles Park\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n"),
            ["https://broken.im/robots.txt"] = (HttpStatusCode.NotFound, string.Empty),
            ["https://broken.im/events"] = (HttpStatusCode.InternalServerError, "oops")
        };

        var registry = new IomSourceRegistry
        {
            Sources =
            [
                new IomEventSource { Id = "blocked", Name = "Blocked", Url = "https://blocked.im/private/events", Strategy = "auto", Enabled = true },
                new IomEventSource { Id = "club", Name = "Running Club", Url = "https://club.im/feed.ics", Strategy = "auto", DefaultCategory = "Sports", DefaultTown = "Douglas", Enabled = true },
                new IomEventSource { Id = "broken", Name = "Broken Site", Url = "https://broken.im/events", Strategy = "json-ld", Enabled = true },
                new IomEventSource { Id = "disabled", Name = "Disabled", Url = "https://club.im/feed.ics", Enabled = false }
            ]
        };

        var tempOut = Path.Combine(Path.GetTempPath(), $"recs-collected-{Guid.NewGuid():N}.json");
        try
        {
            using var client = new HttpClient(new StubHttpHandler(routes));
            var collector = new IomEventCollector(client, new FixedTimeProvider(FixedNow), minDelayPerHostMs: 0);

            var (doc, summary) = await collector.CollectAsync(registry, outputPath: tempOut);

            Assert.Equal(3, summary.Sources.Count);
            Assert.True(summary.Sources.Single(s => s.SourceId == "blocked").SkippedByRobots);
            Assert.NotNull(summary.Sources.Single(s => s.SourceId == "broken").Error);
            Assert.Equal(1, summary.Sources.Single(s => s.SourceId == "club").ExtractedCount);
            Assert.Single(doc.Items);
            Assert.True(File.Exists(tempOut));
        }
        finally
        {
            if (File.Exists(tempOut))
                File.Delete(tempOut);
        }
    }

    [Fact]
    public async Task CollectAsync_PaginatesUpToMaxPages_AndNormalizesDateOnlyJsonLdEndDate()
    {
        const string page1Html = """
            <html><head><script type="application/ld+json">
            {
              "@context": "http://schema.org",
              "@type": "Event",
              "name": "Peel Folk Evening",
              "startDate": "2026-12-20T19:30:00+00:00",
              "endDate": "2026-12-20",
              "location": { "@type": "Place", "name": "Peel Centenary Centre" }
            }
            </script></head></html>
            """;

        const string page2Html = """
            <html><head><script type="application/ld+json">
            {
              "@context": "http://schema.org",
              "@type": "Event",
              "name": "Peel Acoustic Showcase",
              "startDate": "2026-12-27T19:30:00+00:00",
              "endDate": "2026-12-27T22:00:00+00:00",
              "location": { "@type": "Place", "name": "Peel Centenary Centre" }
            }
            </script></head></html>
            """;

        var routes = new Dictionary<string, (HttpStatusCode, string)>
        {
            ["https://events.im/robots.txt"] = (HttpStatusCode.NotFound, string.Empty),
            ["https://events.im/whats-on"] = (HttpStatusCode.OK, page1Html),
            ["https://events.im/whats-on?p=2"] = (HttpStatusCode.OK, page2Html),
            ["https://events.im/whats-on?p=3"] = (HttpStatusCode.OK, "<html><body>No more events</body></html>")
        };

        var registry = new IomSourceRegistry
        {
            Sources =
            [
                new IomEventSource
                {
                    Id = "paginated",
                    Name = "Paginated Source",
                    Url = "https://events.im/whats-on",
                    Strategy = "json-ld",
                    MaxPages = 4,
                    PageQueryParam = "p",
                    DefaultVenue = "Peel Centenary Centre",
                    DefaultTown = "Peel",
                    Enabled = true
                }
            ]
        };

        using var client = new HttpClient(new StubHttpHandler(routes));
        var collector = new IomEventCollector(client, new FixedTimeProvider(FixedNow), minDelayPerHostMs: 0);

        var (doc, summary) = await collector.CollectAsync(registry);

        Assert.Equal(2, summary.Sources.Single().ExtractedCount);
        Assert.Equal(2, doc.Items.Count);
        var folk = doc.Items.Single(i => i.Name == "Peel Folk Evening");
        Assert.NotNull(folk.EventEnd);
        Assert.True(folk.EventEnd > folk.EventStart);
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, (HttpStatusCode Status, string Body)> _routes;

        public StubHttpHandler(Dictionary<string, (HttpStatusCode Status, string Body)> routes) => _routes = routes;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            if (_routes.TryGetValue(url, out var entry))
            {
                return Task.FromResult(new HttpResponseMessage(entry.Status)
                {
                    Content = new StringContent(entry.Body, Encoding.UTF8, "text/plain")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;
        public FixedTimeProvider(DateTimeOffset now) => _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
