using System.Net;
using Microsoft.EntityFrameworkCore;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;
using Recs.Seeder.Iom;

namespace Recs.Tests.Seeding;

public class EventLivenessVerifierTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task VerifyUpcomingEventsAsync_Flags404AndCancellationText_AndUpdatesDatabase()
    {
        using var db = new SqliteMigratedTestDatabase();

        var liveId = IomItemMapper.ToItemId("iom-collected", "live-gig");
        var goneId = IomItemMapper.ToItemId("iom-collected", "deleted-gig");
        var cancelledId = IomItemMapper.ToItemId("iom-collected", "cancelled-race");

        using (var seedCtx = db.CreateContext())
        {
            var loc = new GeoLocation(54.1523, -4.4861);
            seedCtx.Items.AddRange(
                Item.CreateEvent(liveId, "Live Gig", "Live Music", PriceTier.Budget, loc, FixedNow.AddDays(2), FixedNow.AddDays(2).AddHours(3),
                    verificationStatus: VerificationStatus.OfficialListing, confidenceScore: 0.75f),
                Item.CreateEvent(goneId, "Deleted Gig", "Live Music", PriceTier.Budget, loc, FixedNow.AddDays(3), FixedNow.AddDays(3).AddHours(3),
                    verificationStatus: VerificationStatus.OfficialListing, confidenceScore: 0.80f),
                Item.CreateEvent(cancelledId, "Cancelled Race", "Cycling", PriceTier.Free, loc, FixedNow.AddDays(4), FixedNow.AddDays(4).AddHours(2),
                    verificationStatus: VerificationStatus.OfficialListing, confidenceScore: 0.80f));
            await seedCtx.SaveChangesAsync();
        }

        var handler = new StubHttpHandler(url => url switch
        {
            "https://events.im/live" => (HttpStatusCode.OK, "<html><body>Tickets available now!</body></html>"),
            "https://events.im/deleted" => (HttpStatusCode.NotFound, "Not found"),
            "https://events.im/cancelled" => (HttpStatusCode.OK, "<html><body>Sorry, this event has been cancelled due to weather.</body></html>"),
            _ => (HttpStatusCode.OK, "OK")
        });

        var doc = new IomCatalogDocument
        {
            Source = "iom-collected",
            Items =
            [
                new IomCatalogItem { ExternalId = "live-gig", Name = "Live Gig", Type = "Event", EventStart = FixedNow.AddDays(2), SourceUrl = "https://events.im/live" },
                new IomCatalogItem { ExternalId = "deleted-gig", Name = "Deleted Gig", Type = "Event", EventStart = FixedNow.AddDays(3), SourceUrl = "https://events.im/deleted" },
                new IomCatalogItem { ExternalId = "cancelled-race", Name = "Cancelled Race", Type = "Event", EventStart = FixedNow.AddDays(4), SourceUrl = "https://events.im/cancelled" }
            ]
        };

        using var httpClient = new HttpClient(handler);
        var verifier = new EventLivenessVerifier(httpClient, new FixedTimeProvider(FixedNow), maxConcurrency: 2);

        using (var runCtx = db.CreateContext())
        {
            var report = await verifier.VerifyUpcomingEventsAsync([doc], horizonDays: 14, dbContext: runCtx);

            Assert.Equal(3, report.CheckedCount);
            Assert.Equal(1, report.ConfirmedLiveCount);
            Assert.Equal(2, report.FlaggedCancelledCount);
        }

        using (var verifyCtx = db.CreateContext())
        {
            var live = await verifyCtx.Items.SingleAsync(i => i.Id == liveId);
            var gone = await verifyCtx.Items.SingleAsync(i => i.Id == goneId);
            var cancelled = await verifyCtx.Items.SingleAsync(i => i.Id == cancelledId);

            Assert.True(live.IsActive);
            Assert.Equal(FixedNow, live.LastVerifiedAt);
            Assert.True(live.ConfidenceScore >= 0.85f);

            Assert.False(gone.IsActive);
            Assert.Equal(VerificationStatus.FlaggedIssue, gone.VerificationStatus);

            Assert.False(cancelled.IsActive);
            Assert.Equal(VerificationStatus.FlaggedIssue, cancelled.VerificationStatus);
        }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<string, (HttpStatusCode Status, string Body)> _fn;
        public StubHttpHandler(Func<string, (HttpStatusCode Status, string Body)> fn) => _fn = fn;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = _fn(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;
        public FixedTimeProvider(DateTimeOffset now) => _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
