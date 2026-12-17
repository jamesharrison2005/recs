using Recs.Application.Services;

namespace Recs.Seeder.Iom.Collectors;

/// <summary>
/// RFC 5545 iCalendar (.ics) VEVENT extractor for clubs, leagues, and community
/// venues publishing Google Calendar / Pitchero / Teamo feeds.
/// </summary>
public static class IcalEventExtractor
{
    public static IReadOnlyList<IomCatalogItem> Extract(string icsContent, IomEventSource source)
    {
        var parsed = IcalEventParser.Parse(icsContent);
        if (parsed.Count == 0)
            return Array.Empty<IomCatalogItem>();

        var items = new List<IomCatalogItem>(parsed.Count);
        foreach (var ev in parsed)
        {
            if (ev.IsCancelled)
                continue;

            var tags = new List<string>();
            if (source.DefaultTags is not null)
                tags.AddRange(source.DefaultTags);

            var category = source.DefaultCategory;
            if (ev.Categories.Count > 0)
            {
                if (string.Equals(category, "Event", StringComparison.OrdinalIgnoreCase))
                    category = ev.Categories[0];
                tags.AddRange(ev.Categories.Select(c => c.ToLowerInvariant()));
            }

            items.Add(new IomCatalogItem
            {
                ExternalId = ev.Uid,
                Name = ev.Summary,
                Type = "Event",
                Category = category,
                PriceTier = source.DefaultPriceTier ?? "Free",
                Latitude = ev.Latitude,
                Longitude = ev.Longitude,
                Venue = ev.Location ?? source.DefaultVenue,
                Town = source.DefaultTown,
                Tags = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Description = ev.Description,
                EventStart = ev.Start,
                EventEnd = ev.End,
                SourceUrl = ev.Url ?? source.Url,
                IsActive = true
            });
        }

        return items;
    }

    internal static bool TryParseIcalDate(string raw, out DateTimeOffset result)
        => IcalEventParser.TryParseIcalDate(raw, out result);
}
