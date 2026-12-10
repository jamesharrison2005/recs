using Recs.Seeder.Iom.Collectors;

namespace Recs.Tests.Seeding;

public class IomDedicatedAdaptersTests
{
    private static readonly DateTimeOffset Dec2026 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void VisitIomAdapter_ExtractsSimpleviewEventCards()
    {
        const string html = """
            <ol class="productList">
              <li class="Item0 odd p1878261 prodTypeEVEN cat_photog">
                <div class="dates">
                  <span class="datefrom">1 Sept  2026</span>-<span class="dateto">7 Mar  2027</span>
                </div>
                <div class="ProductName">
                  <a class="ProductDetail" href="/whats-on/wild-mann-p1878261">Wild Mann Nature Photography Competition</a>
                </div>
                <div class="desc"><p>Celebrate the Isle of Man&#39;s wildlife.</p></div>
                <address>House Of Manannan, Peel, Isle of Man, IM5 1TA</address>
              </li>
            </ol>
            """;

        var source = new IomEventSource { Id = "visitiom", Name = "Visit IOM", Strategy = "visit-iom", DefaultCategory = "Event", DefaultTags = ["visitiom"] };
        var items = VisitIomAdapter.Extract(html, source);

        Assert.Single(items);
        var ev = items[0];
        Assert.Equal("p1878261", ev.ExternalId);
        Assert.Equal("Wild Mann Nature Photography Competition", ev.Name);
        Assert.Equal("Arts & Culture", ev.Category);
        Assert.Equal("Peel", ev.Town);
        Assert.Equal(new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), ev.EventStart);
        Assert.Equal(2027, ev.EventEnd!.Value.Year);
        Assert.Equal("https://www.visitisleofman.com/whats-on/wild-mann-p1878261", ev.SourceUrl);
    }

    [Fact]
    public void VillaGaietyAdapter_ExtractsShows_AndHandlesCrossYearDateRanges()
    {
        const string html = """
            <div class="event yellow">
              <div class="tile-content">
                <a href="/whats-on/christmas-concert/"><h2>Manx Youth Orchestra Christmas Festival Concert</h2></a>
                <div class="event-location">
                  <span><time>12 Dec</time> | Villa Marina</span>
                </div>
                <div class="event-booking"></div>
              </div>
            </div>
            <div class="event blue">
              <div class="tile-content">
                <a href="/whats-on/winter-play/"><h2>Winter Play</h2></a>
                <div class="event-location">
                  <span><time>11 Dec - 26 Feb</time> | Broadway Cinema</span>
                </div>
                <div class="event-booking"></div>
              </div>
            </div>
            <div class="event green">
              <div class="tile-content">
                <a href="/whats-on/private-hire/"><h2>Private Hire</h2></a>
                <div class="event-location">
                  <span><time>Multiple Dates</time></span>
                </div>
                <div class="event-booking"></div>
              </div>
            </div>
            """;

        var source = new IomEventSource { Id = "vg", Name = "VillaGaiety", Strategy = "villagaiety", DefaultCategory = "Live Music", DefaultTown = "Douglas" };
        var items = VillaGaietyAdapter.Extract(html, source, Dec2026);

        Assert.Equal(2, items.Count);
        Assert.Equal("Live Music", items[0].Category);
        Assert.Equal("Villa Marina", items[0].Venue);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero), items[0].EventStart);

        Assert.Equal("Cinema", items[1].Category);
        Assert.Equal(2026, items[1].EventStart!.Value.Year);
        Assert.Equal(2027, items[1].EventEnd!.Value.Year);
        Assert.Equal(2, items[1].EventEnd!.Value.Month);
    }

    [Fact]
    public void ManxNationalHeritageAdapter_ExtractsCardsAndInfersSites()
    {
        const string html = """
            <div class="col4 item">
              <a href="https://manxnationalheritage.im/whats-on/detail/castle-tour/">
                <div class="image"><span class="badge bg-green">Free Event</span></div>
                <div class="text">
                  <h2>Winter Tour at Castle Rushen</h2>
                  <span class="article-date">19/12/2026</span>
                  <div class="summary"><p>Explore historic Castletown fortress.</p></div>
                </div>
              </a>
            </div>
            """;

        var source = new IomEventSource { Id = "mnh", Name = "MNH", Strategy = "mnh", DefaultCategory = "Arts & Culture", DefaultTags = ["heritage"] };
        var items = ManxNationalHeritageAdapter.Extract(html, source);

        Assert.Single(items);
        var ev = items[0];
        Assert.Equal("castle-tour", ev.ExternalId);
        Assert.Equal("Castle Rushen", ev.Venue);
        Assert.Equal("Castletown", ev.Town);
        Assert.Equal("Free", ev.PriceTier);
        Assert.Equal(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero), ev.EventStart);
    }

    [Fact]
    public void ManxHockeyFixturesAdapter_ExtractsFixturePosts_AndSkipsMatchReports()
    {
        const string json = """
            [
              {
                "id": 901,
                "link": "https://mha.org.im/2026/12/11/mixed-league-fixtures-12-december-2026/",
                "title": { "rendered": "Mixed League Fixtures &#8211; 12 December 2026" },
                "excerpt": { "rendered": "<p>Full Saturday schedule across NSC and Peel.</p>" }
              },
              {
                "id": 902,
                "link": "https://mha.org.im/2026/12/08/match-reports/",
                "title": { "rendered": "Mixed League Match Reports &#8211; 5 December 2026" },
                "excerpt": { "rendered": "<p>Results roundup.</p>" }
              }
            ]
            """;

        var source = new IomEventSource { Id = "mha", Name = "MHA", Strategy = "mha-fixtures", DefaultCategory = "Sports" };
        var items = ManxHockeyFixturesAdapter.Extract(json, source);

        Assert.Single(items);
        Assert.Equal("mha-901", items[0].ExternalId);
        Assert.Equal("Sports", items[0].Category);
        Assert.Equal("NSC", items[0].Venue);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 12, 30, 0, TimeSpan.Zero), items[0].EventStart);
    }
}
