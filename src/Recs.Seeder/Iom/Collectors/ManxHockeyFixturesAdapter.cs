using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Recs.Seeder.Iom.Collectors;

/// <summary>
/// Dedicated adapter for Manx Hockey Association fixture posts via the WordPress REST API
/// (<c>https://mha.org.im/wp-json/wp/v2/posts?search=fixtures&amp;per_page=10</c>).
/// </summary>
public static partial class ManxHockeyFixturesAdapter
{
    public static IReadOnlyList<IomCatalogItem> Extract(string json, IomEventSource source)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<IomCatalogItem>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return Array.Empty<IomCatalogItem>();

            var results = new List<IomCatalogItem>();

            foreach (var post in doc.RootElement.EnumerateArray())
            {
                var title = ExtractRendered(post, "title");
                if (string.IsNullOrWhiteSpace(title) ||
                    !title.Contains("Fixture", StringComparison.OrdinalIgnoreCase) ||
                    title.Contains("Report", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!TryExtractFixtureDate(title, out var matchDay))
                    continue;

                var start = matchDay.AddHours(12).AddMinutes(30);
                var end = matchDay.AddHours(17);

                var id = post.TryGetProperty("id", out var idEl) ? idEl.ToString() : $"{matchDay:yyyyMMdd}";
                var link = post.TryGetProperty("link", out var linkEl) && linkEl.ValueKind == JsonValueKind.String
                    ? linkEl.GetString()
                    : source.Url;

                var excerpt = ExtractRendered(post, "excerpt");
                var tags = new List<string> { "hockey", "spectator", "free-entry", "outdoor", "grassroots" };
                if (source.DefaultTags is not null)
                    tags.AddRange(source.DefaultTags);

                results.Add(new IomCatalogItem
                {
                    ExternalId = $"mha-{id}",
                    Name = title,
                    Type = "Event",
                    Category = "Sports",
                    PriceTier = "Free",
                    Venue = source.DefaultVenue ?? "NSC",
                    Town = source.DefaultTown ?? "Douglas",
                    Tags = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    Description = string.IsNullOrWhiteSpace(excerpt) ? "Manx Hockey Association weekend league fixtures." : excerpt,
                    EventStart = start,
                    EventEnd = end,
                    SourceUrl = link,
                    IsActive = true
                });
            }

            return results;
        }
        catch (JsonException)
        {
            return Array.Empty<IomCatalogItem>();
        }
    }

    internal static bool TryExtractFixtureDate(string title, out DateTimeOffset matchDay)
    {
        matchDay = default;
        var m = TitleDateRegex().Match(title);
        if (!m.Success)
            return false;

        var raw = m.Value.Replace("Sept ", "Sep ", StringComparison.OrdinalIgnoreCase);
        if (DateTime.TryParseExact(
            raw,
            ["d MMMM yyyy", "dd MMMM yyyy", "d MMM yyyy", "dd MMM yyyy"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var dt))
        {
            matchDay = new DateTimeOffset(dt, TimeSpan.Zero);
            return true;
        }

        return false;
    }

    private static string ExtractRendered(JsonElement post, string prop)
    {
        if (post.TryGetProperty(prop, out var container) &&
            container.ValueKind == JsonValueKind.Object &&
            container.TryGetProperty("rendered", out var rendered) &&
            rendered.ValueKind == JsonValueKind.String)
        {
            return JsonLdEventExtractor.CleanHtml(rendered.GetString());
        }

        return string.Empty;
    }

    [GeneratedRegex(@"\b\d{1,2}\s+[A-Za-z]{3,9}\s+\d{4}\b")]
    private static partial Regex TitleDateRegex();
}
