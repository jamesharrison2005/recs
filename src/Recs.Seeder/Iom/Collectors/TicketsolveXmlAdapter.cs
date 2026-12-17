using System.Globalization;
using System.Xml.Linq;
using Recs.Domain.Enums;

namespace Recs.Seeder.Iom.Collectors;

/// <summary>
/// Dedicated adapter for official Ticketsolve box-office XML feeds
/// (e.g. <c>https://kensingtonarts.ticketsolve.com/shows.xml</c>).
/// Automatically skips cancelled, sold-out, and internal payment/fee line items.
/// </summary>
public static class TicketsolveXmlAdapter
{
    private static readonly string[] SkipTitleHints =
    [
        "participation fee",
        "membership fee",
        "deposit only",
        "gift voucher",
        "donation"
    ];

    public static IReadOnlyList<IomCatalogItem> Extract(string xml, IomEventSource source)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return Array.Empty<IomCatalogItem>();

        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml);
        }
        catch
        {
            return Array.Empty<IomCatalogItem>();
        }

        var results = new List<IomCatalogItem>();
        var venues = doc.Root?.Elements("venue") ?? Enumerable.Empty<XElement>();

        foreach (var venueEl in venues)
        {
            var venueName = venueEl.Element("name")?.Value?.Trim();
            var effectiveVenue = !string.IsNullOrWhiteSpace(venueName) ? venueName : source.DefaultVenue;

            var shows = venueEl.Element("shows")?.Elements("show") ?? Enumerable.Empty<XElement>();
            foreach (var showEl in shows)
            {
                var showStatus = showEl.Element("status")?.Value?.Trim();
                if (IsUnavailableStatus(showStatus))
                    continue;

                var showName = showEl.Element("name")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(showName))
                    continue;

                if (SkipTitleHints.Any(h => showName.Contains(h, StringComparison.OrdinalIgnoreCase)))
                    continue;

                var rawDesc = showEl.Element("description")?.Value;
                var description = JsonLdEventExtractor.CleanHtml(rawDesc);
                var showUrl = showEl.Element("url")?.Value?.Trim();
                var xmlCategory = showEl.Element("event_category")?.Value?.Trim();

                var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "indoor", "ticketsolve" };
                if (source.DefaultTags is not null)
                    tags.UnionWith(source.DefaultTags);

                foreach (var tagEl in showEl.Element("tags")?.Elements("tag") ?? Enumerable.Empty<XElement>())
                {
                    if (!string.IsNullOrWhiteSpace(tagEl.Value))
                        tags.Add(tagEl.Value.Trim().ToLowerInvariant());
                }

                var category = InferCategory(showName, xmlCategory, source.DefaultCategory);
                if (category.Equals("Live Music", StringComparison.OrdinalIgnoreCase))
                    tags.Add("live-music");
                else if (category.Equals("Comedy", StringComparison.OrdinalIgnoreCase))
                    tags.Add("comedy");
                else if (category.Equals("Family & Kids", StringComparison.OrdinalIgnoreCase))
                    tags.Add("family-friendly");

                var events = showEl.Element("events")?.Elements("event") ?? Enumerable.Empty<XElement>();
                foreach (var evEl in events)
                {
                    var evStatus = evEl.Element("status")?.Value?.Trim();
                    if (IsUnavailableStatus(evStatus))
                        continue;

                    var rawDate = evEl.Element("date_time_iso")?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(rawDate) ||
                        !DateTimeOffset.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start))
                    {
                        continue;
                    }

                    var evId = evEl.Attribute("id")?.Value?.Trim() ?? $"{showEl.Attribute("id")?.Value}-{start:yyyyMMddHHmm}";
                    var evUrl = evEl.Element("url")?.Value?.Trim();

                    results.Add(new IomCatalogItem
                    {
                        ExternalId = $"ts-{evId}",
                        Name = showName,
                        Type = nameof(ItemType.Event),
                        Category = category,
                        PriceTier = source.DefaultPriceTier ?? "Budget",
                        Venue = effectiveVenue,
                        Town = source.DefaultTown ?? "Douglas",
                        Tags = tags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
                        Description = string.IsNullOrWhiteSpace(description) ? null : description,
                        EventStart = start,
                        EventEnd = start.AddHours(2),
                        SourceUrl = !string.IsNullOrWhiteSpace(evUrl) ? evUrl : (showUrl ?? source.Url),
                        IsActive = true
                    });
                }
            }
        }

        return results;
    }

    private static bool IsUnavailableStatus(string? status) =>
        !string.IsNullOrWhiteSpace(status) &&
        (status.Equals("cancelled", StringComparison.OrdinalIgnoreCase) ||
         status.Equals("canceled", StringComparison.OrdinalIgnoreCase) ||
         status.Equals("sold_out", StringComparison.OrdinalIgnoreCase) ||
         status.Equals("unavailable", StringComparison.OrdinalIgnoreCase));

    private static string InferCategory(string name, string? xmlCategory, string defaultCategory)
    {
        var combined = $"{name} {xmlCategory}".ToLowerInvariant();
        if (combined.Contains("comedy") || combined.Contains("stand-up"))
            return "Comedy";
        if (combined.Contains("music") || combined.Contains("gig") || combined.Contains("band") || combined.Contains("concert") || combined.Contains("soundcheck"))
            return "Live Music";
        if (combined.Contains("art tank") || combined.Contains("youth") || combined.Contains("kids") || combined.Contains("junior") || combined.Contains("family"))
            return "Family & Kids";
        if (combined.Contains("drama") || combined.Contains("theatre") || combined.Contains("workshop") || combined.Contains("art"))
            return "Arts & Culture";

        return defaultCategory;
    }
}
