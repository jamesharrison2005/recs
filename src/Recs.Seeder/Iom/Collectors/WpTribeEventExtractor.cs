using System.Globalization;
using System.Text.Json;

namespace Recs.Seeder.Iom.Collectors;

/// <summary>
/// Extracts events from WordPress "The Events Calendar" REST API responses
/// (<c>/wp-json/tribe/events/v1/events</c>), widely used by local clubs and arts centres.
/// </summary>
public static class WpTribeEventExtractor
{
    public static IReadOnlyList<IomCatalogItem> Extract(string json, IomEventSource source)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<IomCatalogItem>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("events", out var eventsEl) ||
                eventsEl.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<IomCatalogItem>();
            }

            var results = new List<IomCatalogItem>();
            foreach (var ev in eventsEl.EnumerateArray())
            {
                var mapped = MapEvent(ev, source);
                if (mapped is not null)
                    results.Add(mapped);
            }
            return results;
        }
        catch (JsonException)
        {
            return Array.Empty<IomCatalogItem>();
        }
    }

    private static IomCatalogItem? MapEvent(JsonElement ev, IomEventSource source)
    {
        var rawTitle = TryGetString(ev, "title");
        if (string.IsNullOrWhiteSpace(rawTitle))
            return null;

        var rawStart = TryGetString(ev, "utc_start_date") ?? TryGetString(ev, "start_date");
        if (string.IsNullOrWhiteSpace(rawStart) ||
            !DateTimeOffset.TryParse(rawStart, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start))
        {
            return null;
        }

        DateTimeOffset? end = null;
        var rawEnd = TryGetString(ev, "utc_end_date") ?? TryGetString(ev, "end_date");
        if (!string.IsNullOrWhiteSpace(rawEnd) &&
            DateTimeOffset.TryParse(rawEnd, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedEnd) &&
            parsedEnd >= start)
        {
            end = parsedEnd;
        }

        var id = ev.TryGetProperty("id", out var idEl)
            ? idEl.ToString()
            : $"{JsonLdEventExtractor.CleanHtml(rawTitle)}-{start:yyyyMMdd}";

        var title = JsonLdEventExtractor.CleanHtml(rawTitle);
        var description = JsonLdEventExtractor.CleanHtml(TryGetString(ev, "description"));
        var url = TryGetString(ev, "url") ?? source.Url;

        string? venue = source.DefaultVenue;
        string? town = source.DefaultTown;
        double? lat = null;
        double? lon = null;

        if (ev.TryGetProperty("venue", out var venueEl) && venueEl.ValueKind == JsonValueKind.Object)
        {
            var venueName = TryGetString(venueEl, "venue");
            if (!string.IsNullOrWhiteSpace(venueName))
                venue = JsonLdEventExtractor.CleanHtml(venueName);

            var city = TryGetString(venueEl, "city");
            if (!string.IsNullOrWhiteSpace(city))
                town = city.Trim();

            if (TryGetDouble(venueEl, "geo_lat", out var vLat) && TryGetDouble(venueEl, "geo_lng", out var vLon))
            {
                lat = vLat;
                lon = vLon;
            }
        }

        var tags = new List<string>();
        if (source.DefaultTags is not null)
            tags.AddRange(source.DefaultTags);

        var category = source.DefaultCategory;
        if (ev.TryGetProperty("categories", out var catsEl) && catsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var cat in catsEl.EnumerateArray())
            {
                var catName = TryGetString(cat, "name");
                if (!string.IsNullOrWhiteSpace(catName))
                {
                    if (string.Equals(category, "Event", StringComparison.OrdinalIgnoreCase))
                        category = JsonLdEventExtractor.CleanHtml(catName);
                    tags.Add(JsonLdEventExtractor.CleanHtml(catName).ToLowerInvariant());
                }
            }
        }

        if (ev.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in tagsEl.EnumerateArray())
            {
                var tagName = TryGetString(t, "name");
                if (!string.IsNullOrWhiteSpace(tagName))
                    tags.Add(JsonLdEventExtractor.CleanHtml(tagName).ToLowerInvariant());
            }
        }

        var priceTier = MapCostToPriceTier(TryGetString(ev, "cost"), source.DefaultPriceTier);

        return new IomCatalogItem
        {
            ExternalId = id,
            Name = title,
            Type = "Event",
            Category = category,
            PriceTier = priceTier,
            Latitude = lat,
            Longitude = lon,
            Venue = venue,
            Town = town,
            Tags = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description,
            EventStart = start,
            EventEnd = end,
            SourceUrl = url,
            IsActive = true
        };
    }

    private static string MapCostToPriceTier(string? rawCost, string? defaultTier)
    {
        if (string.IsNullOrWhiteSpace(rawCost))
            return defaultTier ?? "Free";

        var trimmed = rawCost.Trim();
        if (trimmed.Contains("free", StringComparison.OrdinalIgnoreCase))
            return "Free";

        // Extract first numeric price (e.g. "£12", "£5 - £15", "0")
        var digits = new string(trimmed.SkipWhile(c => !char.IsDigit(c))
            .TakeWhile(c => char.IsDigit(c) || c == '.')
            .ToArray());

        if (double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount))
        {
            return amount switch
            {
                <= 0.0 => "Free",
                <= 15.0 => "Budget",
                <= 40.0 => "Moderate",
                <= 100.0 => "Expensive",
                _ => "Luxury"
            };
        }

        return defaultTier ?? "Moderate";
    }

    private static string? TryGetString(JsonElement obj, string property)
    {
        if (obj.TryGetProperty(property, out var val) && val.ValueKind == JsonValueKind.String)
            return val.GetString();
        return null;
    }

    private static bool TryGetDouble(JsonElement obj, string property, out double value)
    {
        value = 0;
        if (!obj.TryGetProperty(property, out var el))
            return false;

        if (el.ValueKind == JsonValueKind.Number)
            return el.TryGetDouble(out value);

        if (el.ValueKind == JsonValueKind.String)
            return double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        return false;
    }
}
