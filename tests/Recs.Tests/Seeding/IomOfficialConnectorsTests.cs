using System.Net;
using Recs.Domain.Enums;
using Recs.Seeder.Iom.Collectors;

namespace Recs.Tests.Seeding;

public class IomOfficialConnectorsTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task StravaClubCollector_ParsesPublicClubRides_SkipsPrivate_AndSendsBearerToken()
    {
        const string stravaPayload = """
            [
              {
                "id": 9001,
                "title": "MVW Sunday Steady Loop",
                "description": "60km steady island loop via Peel coffee stop.",
                "activity_type": "Ride",
                "private": false,
                "address": "TT Grandstand, Douglas",
                "start_latlng": [54.1678, -4.4777],
                "upcoming_occurrences": ["2026-12-20T09:00:00Z", "2026-12-27T09:00:00Z"]
              },
              {
                "id": 9002,
                "title": "Members-Only Committee Ride",
                "activity_type": "Ride",
                "private": true,
                "upcoming_occurrences": ["2026-12-21T09:00:00Z"]
              }
            ]
            """;

        string? capturedAuth = null;
        var handler = new StubHttpHandler(req =>
        {
            capturedAuth = req.Headers.Authorization?.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(stravaPayload) };
        });

        using var client = new HttpClient(handler);
        var collector = new StravaClubCollector(client, new FixedTimeProvider(FixedNow));

        var registry = new StravaClubRegistry
        {
            Clubs =
            [
                new StravaClubConfig
                {
                    ClubId = 12345,
                    Name = "Manx Viking Wheelers",
                    DefaultCategory = "Cycling",
                    DefaultTown = "Douglas",
                    Enabled = true
                }
            ]
        };

        var (doc, summary) = await collector.CollectAsync(registry, "test-strava-token");

        Assert.Equal("Bearer test-strava-token", capturedAuth);
        Assert.Equal("iom-strava", doc.Source);
        Assert.Equal(2, summary.FinalEventCount);
        Assert.All(doc.Items, item =>
        {
            Assert.Equal("Cycling", item.Category);
            Assert.Equal(nameof(VerificationStatus.VerifiedOrganiser), item.VerificationStatus);
            Assert.Equal(0.95f, item.ConfidenceScore);
            Assert.Contains("cycling", item.Tags!);
            Assert.Equal(54.1678, item.Latitude);
        });
    }

    [Fact]
    public async Task FacebookPageEventsCollector_ParsesUpcomingInPersonEvents_AndSkipsCancelledOrOnline()
    {
        const string fbPayload = """
            {
              "data": [
                {
                  "id": "fb1001",
                  "name": "Cycle 360 Boxing Day Gravel Spin",
                  "description": "Meet at Cycle 360 Douglas for a 35km gravel spin.",
                  "start_time": "2026-12-26T09:30:00+0000",
                  "end_time": "2026-12-26T12:30:00+0000",
                  "is_canceled": false,
                  "is_online": false,
                  "place": {
                    "name": "Cycle 360",
                    "location": { "city": "Douglas", "latitude": 54.1489, "longitude": -4.4968 }
                  }
                },
                {
                  "id": "fb1002",
                  "name": "Storm-Cancelled Group Ride",
                  "start_time": "2026-12-27T09:00:00+0000",
                  "is_canceled": true,
                  "is_online": false
                },
                {
                  "id": "fb1003",
                  "name": "Zwift Online Meetup",
                  "start_time": "2026-12-28T19:00:00+0000",
                  "is_canceled": false,
                  "is_online": true
                }
              ]
            }
            """;

        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(fbPayload)
        });

        using var client = new HttpClient(handler);
        var tokens = new Dictionary<string, string?> { ["FB_PAGE_TOKEN_CYCLE360"] = "page-secret-token" };
        var collector = new FacebookPageEventsCollector(
            client,
            new FixedTimeProvider(FixedNow),
            key => tokens.GetValueOrDefault(key));

        var registry = new FacebookPagesRegistry
        {
            Pages =
            [
                new FacebookPageConfig
                {
                    PageId = "cycle360iom",
                    Name = "Cycle 360 Isle of Man",
                    TokenEnvVar = "FB_PAGE_TOKEN_CYCLE360",
                    DefaultCategory = "Cycling",
                    DefaultTown = "Douglas",
                    DefaultTags = ["cycling", "gravel"],
                    Enabled = true
                },
                new FacebookPageConfig
                {
                    PageId = "missingtokenpage",
                    Name = "Unconfigured Club",
                    TokenEnvVar = "FB_PAGE_TOKEN_MISSING",
                    Enabled = true
                }
            ]
        };

        var (doc, summary) = await collector.CollectAsync(registry);

        Assert.Equal("iom-facebook", doc.Source);
        var ev = Assert.Single(doc.Items);
        Assert.Equal("Cycle 360 Boxing Day Gravel Spin", ev.Name);
        Assert.Equal("Cycling", ev.Category);
        Assert.Equal(nameof(VerificationStatus.VerifiedOrganiser), ev.VerificationStatus);
        Assert.Equal(0.98f, ev.ConfidenceScore);
        Assert.Equal("https://www.facebook.com/events/fb1001", ev.SourceUrl);
        Assert.Contains(summary.Sources, s => s.SourceId == "fb-missingtokenpage" && s.Error!.Contains("Missing env var"));
    }

    [Fact]
    public void TicketsolveXmlAdapter_ExtractsAvailableShows_AndSkipsCancelledOrFeeLineItems()
    {
        const string sampleXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <venues>
              <venue id="126559698">
                <name><![CDATA[Kensington Arts]]></name>
                <shows>
                  <show id="101">
                    <name><![CDATA[Art Tank Thursday Sessions]]></name>
                    <description><![CDATA[<p>Creative youth art group.</p>]]></description>
                    <url>https://kensingtonarts.ticketsolve.com/shows/101/events</url>
                    <status>available</status>
                    <tags><tag>kac</tag></tags>
                    <events>
                      <event id="501">
                        <date_time_iso>2027-01-07T16:00:00+00:00</date_time_iso>
                        <url>https://kensingtonarts.ticketsolve.com/shows/101/events/501</url>
                        <status>available</status>
                      </event>
                      <event id="502">
                        <date_time_iso>2027-01-14T16:00:00+00:00</date_time_iso>
                        <status>cancelled</status>
                      </event>
                    </events>
                  </show>
                  <show id="102">
                    <name><![CDATA[Connections 2026/27 Cast - Participation Fee - £165]]></name>
                    <status>available</status>
                    <events>
                      <event id="503">
                        <date_time_iso>2027-04-17T09:00:00+01:00</date_time_iso>
                        <status>available</status>
                      </event>
                    </events>
                  </show>
                </shows>
              </venue>
            </venues>
            """;

        var source = new IomEventSource
        {
            Id = "kensingtonarts",
            Name = "Kensington Arts",
            Url = "https://kensingtonarts.ticketsolve.com/shows.xml",
            DefaultCategory = "Arts & Culture",
            DefaultTown = "Douglas"
        };

        var items = TicketsolveXmlAdapter.Extract(sampleXml, source);

        var single = Assert.Single(items);
        Assert.Equal("Art Tank Thursday Sessions", single.Name);
        Assert.Equal("Family & Kids", single.Category);
        Assert.Equal("Kensington Arts", single.Venue);
        Assert.Equal("https://kensingtonarts.ticketsolve.com/shows/101/events/501", single.SourceUrl);
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _fn;
        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) => _fn = fn;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_fn(request));
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;
        public FixedTimeProvider(DateTimeOffset now) => _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
