using System.Globalization;
using System.Text.RegularExpressions;

namespace Recs.Seeder.Iom.Collectors;

/// <summary>
/// Dedicated adapter for Manx National Heritage What's On listings
/// (<c>https://manxnationalheritage.im/whats-on/</c>).
/// </summary>
public static partial class ManxNationalHeritageAdapter
{
    public static IReadOnlyList<IomCatalogItem> Extract(string html, IomEventSource source)
    {
        if (string.IsNullOrWhiteSpace(html))
            return Array.Empty<IomCatalogItem>();

        var results = new List<IomCatalogItem>();
        int seq = 0;

        foreach (Match card in CardRegex().Matches(html))
        {
            var body = card.Groups["body"].Value;

            var linkMatch = LinkRegex().Match(body);
            var titleMatch = TitleRegex().Match(body);
            var dateMatch = DateRegex().Match(body);
            if (!titleMatch.Success || !dateMatch.Success)
                continue;

            var name = JsonLdEventExtractor.CleanHtml(titleMatch.Groups["title"].Value);
            if (string.IsNullOrWhiteSpace(name))
                continue;

            var rawDate = JsonLdEventExtractor.CleanHtml(dateMatch.Groups["date"].Value);
            if (!TryParseUkDateOrRange(rawDate, out var start, out var end))
                continue;

            var href = linkMatch.Success ? linkMatch.Groups["href"].Value.Trim() : source.Url;
            var badgeMatch = BadgeRegex().Match(body);
            var badge = badgeMatch.Success ? JsonLdEventExtractor.CleanHtml(badgeMatch.Groups["badge"].Value) : null;

            var summaryMatch = SummaryRegex().Match(body);
            var description = summaryMatch.Success ? JsonLdEventExtractor.CleanHtml(summaryMatch.Groups["summary"].Value) : null;

            var tags = new List<string>();
            if (source.DefaultTags is not null)
                tags.AddRange(source.DefaultTags);
            if (!string.IsNullOrWhiteSpace(badge))
                tags.Add(badge.ToLowerInvariant());

            var venue = InferHeritageSite($"{name} {description}") ?? source.DefaultVenue ?? "Manx Museum";
            var town = venue switch
            {
                "House of Manannan" or "Peel Castle" => "Peel",
                "Castle Rushen" => "Castletown",
                "Laxey Wheel" => "Laxey",
                "Cregneash" => "Port Erin",
                _ => source.DefaultTown ?? "Douglas"
            };

            var slug = href.Trim('/').Split('/').LastOrDefault();
            var externalId = !string.IsNullOrWhiteSpace(slug) && !slug.StartsWith("__trashed", StringComparison.OrdinalIgnoreCase)
                ? slug
                : $"mnh-{++seq}-{start:yyyyMMdd}";

            results.Add(new IomCatalogItem
            {
                ExternalId = externalId,
                Name = name,
                Type = "Event",
                Category = source.DefaultCategory,
                PriceTier = tags.Any(t => t.Contains("free")) ? "Free" : (source.DefaultPriceTier ?? "Budget"),
                Venue = venue,
                Town = town,
                Tags = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Description = string.IsNullOrWhiteSpace(description) ? null : description,
                EventStart = start,
                EventEnd = end,
                SourceUrl = href,
                IsActive = true
            });
        }

        return results;
    }

    internal static bool TryParseUkDateOrRange(string raw, out DateTimeOffset start, out DateTimeOffset end)
    {
        start = default;
        end = default;

        var parts = raw.Split(['-', '–'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return false;

        if (!TryParseUkDate(parts[0], out start))
            return false;

        if (parts.Length >= 2 && TryParseUkDate(parts[1], out var endDay) && endDay >= start)
        {
            end = endDay.AddHours(23).AddMinutes(59);
        }
        else
        {
            end = start.AddHours(23).AddMinutes(59);
        }

        return true;
    }

    private static bool TryParseUkDate(string raw, out DateTimeOffset result)
    {
        if (DateTime.TryParseExact(
            raw.Trim(),
            ["dd/MM/yyyy", "d/M/yyyy", "d MMM yyyy", "dd MMM yyyy"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var dt))
        {
            result = new DateTimeOffset(dt, TimeSpan.Zero);
            return true;
        }

        result = default;
        return false;
    }

    private static string? InferHeritageSite(string text)
    {
        string[] sites = ["House of Manannan", "Peel Castle", "Castle Rushen", "Laxey Wheel", "Cregneash", "Manx Museum"];
        foreach (var site in sites)
        {
            if (text.Contains(site, StringComparison.OrdinalIgnoreCase))
                return site;
        }
        return null;
    }

    [GeneratedRegex(@"<div\s+class=""col4\s+item""[^>]*>(?<body>.*?)</a>\s*</div>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CardRegex();

    [GeneratedRegex(@"<a\s+href=""(?<href>[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"<h2>(?<title>.*?)</h2>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<span\s+class=""article-date""[^>]*>(?<date>.*?)</span>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DateRegex();

    [GeneratedRegex(@"<span\s+class=""badge[^""]*""[^>]*>(?<badge>.*?)</span>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex BadgeRegex();

    [GeneratedRegex(@"<div\s+class=""summary""[^>]*>(?<summary>.*?)</div>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SummaryRegex();
}
