using System.Globalization;
using System.Text.RegularExpressions;

namespace Recs.Seeder.Iom.Collectors;

/// <summary>
/// Dedicated adapter for VillaGaiety's What's On listing
/// (<c>https://www.villagaiety.com/whats-on/</c>), covering Villa Marina,
/// Gaiety Theatre, and Broadway Cinema in Douglas.
/// </summary>
public static partial class VillaGaietyAdapter
{
    private const string BaseOrigin = "https://www.villagaiety.com";

    public static IReadOnlyList<IomCatalogItem> Extract(
        string html,
        IomEventSource source,
        DateTimeOffset? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(html))
            return Array.Empty<IomCatalogItem>();

        var now = utcNow ?? DateTimeOffset.UtcNow;
        var results = new List<IomCatalogItem>();
        int seq = 0;

        foreach (Match tile in TileContentRegex().Matches(html))
        {
            var body = tile.Groups["body"].Value;
            var headerMatch = TitleLinkRegex().Match(body);
            if (!headerMatch.Success)
                continue;

            var href = headerMatch.Groups["href"].Value.Trim();
            var name = JsonLdEventExtractor.CleanHtml(headerMatch.Groups["name"].Value);
            if (string.IsNullOrWhiteSpace(name))
                continue;

            var locMatch = EventLocationRegex().Match(body);
            if (!locMatch.Success)
                continue;

            var rawTime = JsonLdEventExtractor.CleanHtml(locMatch.Groups["time"].Value);
            var venue = JsonLdEventExtractor.CleanHtml(locMatch.Groups["venue"].Value);
            if (string.IsNullOrWhiteSpace(venue))
                venue = source.DefaultVenue ?? "Villa Marina";

            if (!TryParseVillaDateRange(rawTime, now, out var start, out var end))
                continue;

            var category = InferCategory(venue, name, source.DefaultCategory);
            var tags = new List<string>();
            if (source.DefaultTags is not null)
                tags.AddRange(source.DefaultTags);

            if (category.Equals("Cinema", StringComparison.OrdinalIgnoreCase))
                tags.Add("cinema");
            else if (category.Equals("Live Music", StringComparison.OrdinalIgnoreCase))
                tags.Add("live-music");
            else if (category.Equals("Comedy", StringComparison.OrdinalIgnoreCase))
                tags.Add("comedy");

            var slug = href.Trim('/').Split('/').LastOrDefault();
            var externalId = !string.IsNullOrWhiteSpace(slug) ? slug : $"vg-{++seq}-{start:yyyyMMdd}";
            var url = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? href
                : $"{BaseOrigin}{(href.StartsWith('/') ? "" : "/")}{href}";

            results.Add(new IomCatalogItem
            {
                ExternalId = externalId,
                Name = name,
                Type = "Event",
                Category = category,
                PriceTier = source.DefaultPriceTier ?? "Moderate",
                Venue = venue,
                Town = source.DefaultTown ?? "Douglas",
                Tags = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Description = $"{name} at {venue} ({rawTime}).",
                EventStart = start,
                EventEnd = end,
                SourceUrl = url,
                IsActive = true
            });
        }

        return results;
    }

    internal static bool TryParseVillaDateRange(
        string raw,
        DateTimeOffset referenceNow,
        out DateTimeOffset start,
        out DateTimeOffset end)
    {
        start = default;
        end = default;

        if (string.IsNullOrWhiteSpace(raw) || raw.Contains("Multiple", StringComparison.OrdinalIgnoreCase))
            return false;

        var cleaned = raw.Replace("Sept", "Sep", StringComparison.OrdinalIgnoreCase).Trim();

        // Format 1: "10 - 15 Dec"
        var sameMonth = SameMonthRangeRegex().Match(cleaned);
        if (sameMonth.Success)
        {
            var d1 = sameMonth.Groups["d1"].Value;
            var d2 = sameMonth.Groups["d2"].Value;
            var mon = sameMonth.Groups["mon"].Value;
            if (TryResolveDayMonth($"{d1} {mon}", referenceNow, out start) &&
                TryResolveDayMonth($"{d2} {mon}", referenceNow, out var endDay))
            {
                end = endDay.AddHours(23).AddMinutes(59);
                return end >= start;
            }
        }

        // Format 2: "11 Dec - 26 Feb"
        var crossMonth = CrossMonthRangeRegex().Match(cleaned);
        if (crossMonth.Success)
        {
            var p1 = crossMonth.Groups["p1"].Value.Trim();
            var p2 = crossMonth.Groups["p2"].Value.Trim();
            if (TryResolveDayMonth(p1, referenceNow, out start) &&
                TryResolveDayMonth(p2, start, out var endDay))
            {
                end = endDay.AddHours(23).AddMinutes(59);
                return end >= start;
            }
        }

        // Format 3: "12 Dec" or "12 Dec 2026"
        if (TryResolveDayMonth(cleaned, referenceNow, out start))
        {
            end = start.AddHours(23).AddMinutes(59);
            return true;
        }

        return false;
    }

    private static bool TryResolveDayMonth(string raw, DateTimeOffset referenceNow, out DateTimeOffset result)
    {
        var trimmed = raw.Trim();
        if (DateTime.TryParseExact(
            trimmed,
            ["d MMM yyyy", "dd MMM yyyy", "d MMMM yyyy"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var exactWithYear))
        {
            result = new DateTimeOffset(exactWithYear, TimeSpan.Zero);
            return true;
        }

        // Try current year first; if more than 30 days in the past, roll to next year (e.g., Dec -> Jan/Feb).
        foreach (var year in new[] { referenceNow.Year, referenceNow.Year + 1 })
        {
            if (DateTime.TryParseExact(
                $"{trimmed} {year}",
                ["d MMM yyyy", "dd MMM yyyy", "d MMMM yyyy"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var dt))
            {
                var candidate = new DateTimeOffset(dt, TimeSpan.Zero);
                if (year == referenceNow.Year && candidate < referenceNow.AddDays(-30))
                    continue;

                result = candidate;
                return true;
            }
        }

        result = default;
        return false;
    }

    private static string InferCategory(string venue, string name, string defaultCategory)
    {
        if (venue.Contains("Dragon", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Pop-In and Play", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Soft Play", StringComparison.OrdinalIgnoreCase))
            return "Family & Kids";
        if (venue.Contains("Cinema", StringComparison.OrdinalIgnoreCase))
            return "Cinema";
        if (name.Contains("Comedy", StringComparison.OrdinalIgnoreCase) || name.Contains("Stand-Up", StringComparison.OrdinalIgnoreCase))
            return "Comedy";
        if (name.Contains("Concert", StringComparison.OrdinalIgnoreCase) || name.Contains("Orchestra", StringComparison.OrdinalIgnoreCase) || name.Contains("Symphony", StringComparison.OrdinalIgnoreCase))
            return "Live Music";
        if (venue.Contains("Gaiety", StringComparison.OrdinalIgnoreCase))
            return "Arts & Culture";

        return defaultCategory;
    }

    [GeneratedRegex(@"<div\s+class=""tile-content""[^>]*>(?<body>.*?)<div\s+class=""event-booking""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TileContentRegex();

    [GeneratedRegex(@"<a\s+href=""(?<href>[^""]+)""[^>]*>\s*<h2>(?<name>.*?)</h2>\s*</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleLinkRegex();

    [GeneratedRegex(@"<div\s+class=""event-location""[^>]*>\s*<span>\s*<time>(?<time>[^<]+)</time>(?:\s*\|\s*(?<venue>[^<]+))?\s*</span>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex EventLocationRegex();

    [GeneratedRegex(@"^(?<d1>\d{1,2})\s*-\s*(?<d2>\d{1,2})\s+(?<mon>[A-Za-z]+)$")]
    private static partial Regex SameMonthRangeRegex();

    [GeneratedRegex(@"^(?<p1>\d{1,2}\s+[A-Za-z]+(?:\s+\d{4})?)\s*-\s*(?<p2>\d{1,2}\s+[A-Za-z]+(?:\s+\d{4})?)$")]
    private static partial Regex CrossMonthRangeRegex();
}
