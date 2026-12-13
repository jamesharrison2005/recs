using System.Globalization;
using System.Text.RegularExpressions;

namespace Recs.Seeder.Iom.Collectors;

/// <summary>
/// Dedicated adapter for Visit Isle of Man's Simpleview DMS What's On listing
/// (<c>https://www.visitisleofman.com/whats-on</c>).
/// </summary>
public static partial class VisitIomAdapter
{
    private const string BaseOrigin = "https://www.visitisleofman.com";

    public static IReadOnlyList<IomCatalogItem> Extract(string html, IomEventSource source)
    {
        if (string.IsNullOrWhiteSpace(html))
            return Array.Empty<IomCatalogItem>();

        var results = new List<IomCatalogItem>();

        foreach (Match liMatch in ListItemRegex().Matches(html))
        {
            var classes = liMatch.Groups["classes"].Value;
            var body = liMatch.Groups["body"].Value;

            var nameMatch = ProductNameRegex().Match(body);
            if (!nameMatch.Success)
                continue;

            var href = nameMatch.Groups["href"].Value.Trim();
            var name = JsonLdEventExtractor.CleanHtml(nameMatch.Groups["name"].Value);
            if (string.IsNullOrWhiteSpace(name))
                continue;

            var dateFromMatch = DateFromRegex().Match(body);
            if (!dateFromMatch.Success || !TryParseVisitDate(dateFromMatch.Groups["val"].Value, out var start))
                continue;

            DateTimeOffset? end = null;
            var dateToMatch = DateToRegex().Match(body);
            if (dateToMatch.Success && TryParseVisitDate(dateToMatch.Groups["val"].Value, out var parsedEnd) && parsedEnd >= start)
            {
                end = parsedEnd.AddHours(23).AddMinutes(59);
            }
            else
            {
                end = start.AddHours(23).AddMinutes(59);
            }

            var descMatch = DescRegex().Match(body);
            var description = descMatch.Success ? JsonLdEventExtractor.CleanHtml(descMatch.Groups["desc"].Value) : null;

            var addrMatch = AddressRegex().Match(body);
            var address = addrMatch.Success ? JsonLdEventExtractor.CleanHtml(addrMatch.Groups["addr"].Value) : null;

            var idMatch = ProductIdRegex().Match(classes);
            var externalId = idMatch.Success ? idMatch.Value : $"{name}-{start:yyyyMMdd}";

            var url = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? href
                : $"{BaseOrigin}{(href.StartsWith('/') ? "" : "/")}{href}";

            var category = InferCategory(classes, name, source.DefaultCategory);
            var tags = new List<string>();
            if (source.DefaultTags is not null)
                tags.AddRange(source.DefaultTags);

            if (category.Equals("Cycling", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("cycling");
                tags.Add("sports");
                tags.Add("outdoor");
            }
            else if (category.Equals("Watersports", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("watersports");
                tags.Add("sports");
                tags.Add("outdoor");
            }
            else if (category.Equals("Outdoor & Walking", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("walking");
                tags.Add("outdoor");
            }
            else if (category.Equals("Sports", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("sports");
                tags.Add("outdoor");
                if (name.Contains("motorcycle", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("sidecar", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("rally", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("trial", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("tt ", StringComparison.OrdinalIgnoreCase))
                {
                    tags.Add("motorsport");
                }
            }
            else if (category.Equals("Live Music", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("live-music");
                tags.Add("indoor");
            }
            else if (category.Equals("Arts & Culture", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("arts");
                tags.Add("indoor");
            }

            results.Add(new IomCatalogItem
            {
                ExternalId = externalId,
                Name = name,
                Type = "Event",
                Category = category,
                PriceTier = source.DefaultPriceTier ?? "Free",
                Venue = !string.IsNullOrWhiteSpace(address) ? address : source.DefaultVenue,
                Town = InferTownFromAddress(address) ?? source.DefaultTown,
                Tags = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Description = string.IsNullOrWhiteSpace(description) ? null : description,
                EventStart = start,
                EventEnd = end,
                SourceUrl = url,
                IsActive = true
            });
        }

        return results;
    }

    internal static bool TryParseVisitDate(string raw, out DateTimeOffset result)
    {
        var normalized = WhitespaceRegex().Replace(raw.Trim(), " ")
            .Replace("Sept ", "Sep ", StringComparison.OrdinalIgnoreCase);

        string[] formats = ["d MMM yyyy", "dd MMM yyyy", "d MMMM yyyy", "dd MMMM yyyy"];
        if (DateTime.TryParseExact(
            normalized,
            formats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var dt))
        {
            result = new DateTimeOffset(dt, TimeSpan.Zero);
            return true;
        }

        return DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out result);
    }

    private static string InferCategory(string classes, string name, string defaultCategory)
    {
        var combined = $"{classes} {name}".ToLowerInvariant();
        if (combined.Contains("cycling") || combined.Contains("gran fondo") || combined.Contains("gravel fondo") || combined.Contains("bicycle") || combined.Contains("mtb"))
            return "Cycling";
        if (combined.Contains("kayak") || combined.Contains("coasteer") || combined.Contains("paddleboard") || combined.Contains("sailing") || combined.Contains("regatta") || combined.Contains("sea swim"))
            return "Watersports";
        if (combined.Contains("walk") || combined.Contains("hike") || combined.Contains("hiking") || combined.Contains("guided tour") || combined.Contains("trail"))
            return "Outdoor & Walking";
        if (combined.Contains("sport") || combined.Contains("race") || combined.Contains("marathon") || combined.Contains("tt ") || combined.Contains("rally") || combined.Contains("trial") || combined.Contains("motorcycle") || combined.Contains("sidecar"))
            return "Sports";
        if (combined.Contains("music") || combined.Contains("concert") || combined.Contains("festival") || combined.Contains("gig") || combined.Contains("celtic"))
            return "Live Music";
        if (combined.Contains("food") || combined.Contains("drink") || combined.Contains("market"))
            return "Food & Drink";
        if (combined.Contains("art") || combined.Contains("exhibition") || combined.Contains("photog") || combined.Contains("theatre") || combined.Contains("museum") || combined.Contains("heritage") || combined.Contains("comedy"))
            return "Arts & Culture";

        return defaultCategory;
    }

    private static string? InferTownFromAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return null;

        string[] towns = ["Peel", "Ramsey", "Castletown", "Port Erin", "Port St Mary", "Laxey", "Onchan", "Kirk Michael", "Ballasalla", "Douglas"];
        foreach (var town in towns)
        {
            if (address.Contains(town, StringComparison.OrdinalIgnoreCase))
                return town;
        }
        return null;
    }

    [GeneratedRegex(@"<li\s+class=""(?<classes>Item\d+[^""]*prodTypeEVEN[^""]*)"">(?<body>.*?)</li>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ListItemRegex();

    [GeneratedRegex(@"<div\s+class=""ProductName""[^>]*>\s*<a[^>]+href=""(?<href>[^""]+)""[^>]*>(?<name>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ProductNameRegex();

    [GeneratedRegex(@"<span\s+class=""datefrom""[^>]*>(?<val>.*?)</span>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DateFromRegex();

    [GeneratedRegex(@"<span\s+class=""dateto""[^>]*>(?<val>.*?)</span>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DateToRegex();

    [GeneratedRegex(@"<div\s+class=""desc""[^>]*>(?<desc>.*?)</div>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DescRegex();

    [GeneratedRegex(@"<address[^>]*>(?<addr>.*?)</address>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AddressRegex();

    [GeneratedRegex(@"\bp\d+\b", RegexOptions.IgnoreCase)]
    private static partial Regex ProductIdRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
