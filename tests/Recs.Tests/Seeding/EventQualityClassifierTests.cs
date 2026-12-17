using Recs.Domain.Enums;
using Recs.Seeder.Iom;
using Recs.Seeder.Iom.Collectors;

namespace Recs.Tests.Seeding;

public class EventQualityClassifierTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Evaluate_DropsCancelledPostponedTbcAndAmbiguousSeasonSpans()
    {
        var cancelled = new IomCatalogItem
        {
            ExternalId = "c1",
            Name = "Winter Road Race (Cancelled)",
            Type = "Event",
            Category = "Cycling",
            EventStart = FixedNow.AddDays(3),
            EventEnd = FixedNow.AddDays(3).AddHours(3)
        };
        var tbc = new IomCatalogItem
        {
            ExternalId = "c2",
            Name = "Spring Hill Climb TBC",
            Type = "Event",
            Category = "Cycling",
            EventStart = FixedNow.AddDays(10),
            EventEnd = FixedNow.AddDays(10).AddHours(2)
        };
        var photoComp = new IomCatalogItem
        {
            ExternalId = "c3",
            Name = "Wild Mann Nature Photography Competition",
            Type = "Event",
            Category = "Arts & Culture",
            EventStart = FixedNow.AddDays(-30),
            EventEnd = FixedNow.AddDays(150)
        };
        var raceSeason = new IomCatalogItem
        {
            ExternalId = "c4",
            Name = "ARA Motorcycle & Sidecar Race Meeting",
            Type = "Event",
            Category = "Sports",
            EventStart = FixedNow.AddDays(5),
            EventEnd = FixedNow.AddDays(103)
        };

        Assert.Equal(EventQualityAction.Drop, EventQualityClassifier.Evaluate(cancelled, FixedNow).Action);
        Assert.Equal(EventQualityAction.Drop, EventQualityClassifier.Evaluate(tbc, FixedNow).Action);
        Assert.Equal(EventQualityAction.Drop, EventQualityClassifier.Evaluate(photoComp, FixedNow).Action);
        Assert.Equal(EventQualityAction.Drop, EventQualityClassifier.Evaluate(raceSeason, FixedNow).Action);
    }

    [Fact]
    public void Evaluate_ReclassifiesLongRunningToursExhibitionsAndSoftPlayToActivity()
    {
        var tour = new IomCatalogItem
        {
            ExternalId = "t1",
            Name = "Isle of Man Highlights – Guided Sightseeing Tour",
            Type = "Event",
            Category = "Event",
            Town = "Douglas",
            EventStart = FixedNow.AddDays(5),
            EventEnd = FixedNow.AddDays(278)
        };

        var softPlay = new IomCatalogItem
        {
            ExternalId = "t2",
            Name = "Pop-In and Play at Dragon's Castle",
            Type = "Event",
            Category = "Live Music",
            Venue = "Dragon's Castle",
            Town = "Douglas",
            Tags = ["live-music", "indoor"],
            EventStart = FixedNow.AddDays(-2),
            EventEnd = FixedNow.AddDays(72)
        };

        var tourDecision = EventQualityClassifier.Evaluate(tour, FixedNow);
        Assert.Equal(EventQualityAction.ReclassifyAsActivity, tourDecision.Action);
        Assert.Equal("Activity", tourDecision.Item!.Type);
        Assert.Equal("Attractions", tourDecision.Item.Category);
        Assert.Null(tourDecision.Item.EventStart);
        Assert.Contains("seasonal", tourDecision.Item.Tags!);

        var playDecision = EventQualityClassifier.Evaluate(softPlay, FixedNow);
        Assert.Equal(EventQualityAction.ReclassifyAsActivity, playDecision.Action);
        Assert.Equal("Activity", playDecision.Item!.Type);
        Assert.Equal("Family & Kids", playDecision.Item.Category);
        Assert.DoesNotContain("live-music", playDecision.Item.Tags!);
    }

    [Fact]
    public void Deduplicator_MergesCrossSourcePrefixDuplicates_PreferringHigherTrustSource()
    {
        var mnhExhibition = new IomCatalogItem
        {
            ExternalId = "mnh-nature",
            Name = "The Nature Exploratorium",
            Type = "Event",
            Category = "Arts & Culture",
            Venue = "Manx Museum",
            Town = "Douglas",
            EventStart = FixedNow.AddDays(-60),
            EventEnd = FixedNow.AddDays(300),
            VerificationStatus = nameof(VerificationStatus.ConfirmedTicketed),
            ConfidenceScore = 0.95f,
            SourceName = "Manx National Heritage"
        };

        var visitIomCopy = new IomCatalogItem
        {
            ExternalId = "visit-nature",
            Name = "The Nature Exploratorium & History of the Future",
            Type = "Event",
            Category = "Event",
            Town = "Douglas",
            EventStart = FixedNow.AddDays(-30),
            EventEnd = FixedNow.AddDays(180),
            VerificationStatus = nameof(VerificationStatus.OfficialListing),
            ConfidenceScore = 0.80f,
            SourceName = "Visit Isle of Man"
        };

        var result = EventDeduplicatorAndEnricher.Process([visitIomCopy, mnhExhibition], utcNow: FixedNow);

        var merged = Assert.Single(result);
        Assert.Equal("Activity", merged.Type);
        Assert.Equal("mnh-nature", merged.ExternalId);
        Assert.Equal(nameof(VerificationStatus.ConfirmedTicketed), merged.VerificationStatus);
        Assert.Equal("Manx National Heritage", merged.SourceName);
    }

    [Fact]
    public void Extractors_SkipCancelledJsonLdAndIcalEvents()
    {
        const string cancelledJsonLd = """
            <html><head><script type="application/ld+json">
            {
              "@context": "https://schema.org",
              "@type": "Event",
              "name": "Cancelled Show",
              "eventStatus": "https://schema.org/EventCancelled",
              "startDate": "2026-12-22T19:00:00Z"
            }
            </script></head></html>
            """;

        const string cancelledIcal = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:cancelled-ride-1
            SUMMARY:Sunday Club Ride
            STATUS:CANCELLED
            DTSTART:20261220T090000Z
            DTEND:20261220T120000Z
            END:VEVENT
            END:VCALENDAR
            """;

        var source = new IomEventSource { Id = "test", Name = "Test", DefaultTown = "Douglas" };

        Assert.Empty(JsonLdEventExtractor.Extract(cancelledJsonLd, source));
        Assert.Empty(IcalEventExtractor.Extract(cancelledIcal, source));
    }
}
