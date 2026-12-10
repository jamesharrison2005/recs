using System.Globalization;
using System.Text;

namespace Recs.Seeder.Iom.Collectors;

/// <summary>
/// RFC 5545 iCalendar (.ics) VEVENT extractor for clubs, leagues, and community
/// venues publishing Google Calendar / Pitchero / Teamo feeds.
/// </summary>
public static class IcalEventExtractor
{
    public static IReadOnlyList<IomCatalogItem> Extract(string icsContent, IomEventSource source)
    {
        if (string.IsNullOrWhiteSpace(icsContent))
            return Array.Empty<IomCatalogItem>();

        var lines = UnfoldLines(icsContent);
        var items = new List<IomCatalogItem>();
        Dictionary<string, string>? current = null;
        int sequence = 0;

        foreach (var line in lines)
        {
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }

            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (current is not null)
                {
                    var mapped = MapEvent(current, source, ++sequence);
                    if (mapped is not null)
                        items.Add(mapped);
                }
                current = null;
                continue;
            }

            if (current is null)
                continue;

            int colonIdx = line.IndexOf(':');
            if (colonIdx <= 0)
                continue;

            var keyPart = line[..colonIdx];
            var valuePart = line[(colonIdx + 1)..];

            // Strip parameters like DTSTART;TZID=Europe/London -> DTSTART
            int semiIdx = keyPart.IndexOf(';');
            var propName = semiIdx > 0 ? keyPart[..semiIdx].Trim() : keyPart.Trim();

            if (!current.ContainsKey(propName))
                current[propName] = valuePart;
        }

        return items;
    }

    private static IomCatalogItem? MapEvent(Dictionary<string, string> props, IomEventSource source, int sequence)
    {
        if (!props.TryGetValue("SUMMARY", out var rawSummary) || string.IsNullOrWhiteSpace(rawSummary))
            return null;

        if (!props.TryGetValue("DTSTART", out var rawStart) || !TryParseIcalDate(rawStart, out var start))
            return null;

        DateTimeOffset? end = null;
        if (props.TryGetValue("DTEND", out var rawEnd) && TryParseIcalDate(rawEnd, out var parsedEnd))
        {
            end = parsedEnd >= start ? parsedEnd : start.AddHours(2);
        }

        var name = UnescapeText(rawSummary).Trim();
        var uid = props.TryGetValue("UID", out var rawUid) && !string.IsNullOrWhiteSpace(rawUid)
            ? rawUid.Trim()
            : $"{sequence}-{start:yyyyMMddHHmm}";

        var locationText = props.TryGetValue("LOCATION", out var rawLoc) && !string.IsNullOrWhiteSpace(rawLoc)
            ? UnescapeText(rawLoc).Trim()
            : null;

        var description = props.TryGetValue("DESCRIPTION", out var rawDesc) && !string.IsNullOrWhiteSpace(rawDesc)
            ? UnescapeText(rawDesc).Trim()
            : null;

        var url = props.TryGetValue("URL", out var rawUrl) && !string.IsNullOrWhiteSpace(rawUrl)
            ? rawUrl.Trim()
            : source.Url;

        var tags = new List<string>();
        if (source.DefaultTags is not null)
            tags.AddRange(source.DefaultTags);

        var category = source.DefaultCategory;
        if (props.TryGetValue("CATEGORIES", out var rawCats) && !string.IsNullOrWhiteSpace(rawCats))
        {
            var cats = UnescapeText(rawCats)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (cats.Length > 0 && string.Equals(category, "Event", StringComparison.OrdinalIgnoreCase))
                category = cats[0];
            tags.AddRange(cats.Select(c => c.ToLowerInvariant()));
        }

        double? lat = null;
        double? lon = null;
        if (props.TryGetValue("GEO", out var rawGeo) && !string.IsNullOrWhiteSpace(rawGeo))
        {
            var geoParts = rawGeo.Split(';', StringSplitOptions.TrimEntries);
            if (geoParts.Length == 2 &&
                double.TryParse(geoParts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedLat) &&
                double.TryParse(geoParts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedLon))
            {
                lat = parsedLat;
                lon = parsedLon;
            }
        }

        return new IomCatalogItem
        {
            ExternalId = uid,
            Name = name,
            Type = "Event",
            Category = category,
            PriceTier = source.DefaultPriceTier ?? "Free",
            Latitude = lat,
            Longitude = lon,
            Venue = locationText ?? source.DefaultVenue,
            Town = source.DefaultTown,
            Tags = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Description = description,
            EventStart = start,
            EventEnd = end,
            SourceUrl = url,
            IsActive = true
        };
    }

    private static List<string> UnfoldLines(string content)
    {
        var rawLines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var unfolded = new List<string>(rawLines.Length);
        var buffer = new StringBuilder();

        foreach (var line in rawLines)
        {
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t'))
            {
                buffer.Append(line[1..]);
            }
            else
            {
                if (buffer.Length > 0)
                {
                    unfolded.Add(buffer.ToString());
                    buffer.Clear();
                }
                buffer.Append(line);
            }
        }

        if (buffer.Length > 0)
            unfolded.Add(buffer.ToString());

        return unfolded;
    }

    internal static bool TryParseIcalDate(string raw, out DateTimeOffset result)
    {
        var value = raw.Trim();
        string[] formats =
        [
            "yyyyMMdd'T'HHmmss'Z'",
            "yyyyMMdd'T'HHmmss",
            "yyyyMMdd"
        ];

        if (DateTime.TryParseExact(
            value,
            formats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var dt))
        {
            result = new DateTimeOffset(dt, TimeSpan.Zero);
            return true;
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out result);
    }

    private static string UnescapeText(string text) => text
        .Replace("\\n", " ", StringComparison.OrdinalIgnoreCase)
        .Replace("\\,", ",")
        .Replace("\\;", ";")
        .Replace("\\\\", "\\");
}
