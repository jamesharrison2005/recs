using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Recs.Seeder.Iom.Collectors;

/// <summary>
/// Extracts standardized Schema.org Event / SportsEvent / MusicEvent objects from
/// &lt;script type="application/ld+json"&gt; blocks embedded in HTML pages.
/// </summary>
public static partial class JsonLdEventExtractor
{
    public static IReadOnlyList<IomCatalogItem> Extract(string html, IomEventSource source)
    {
        if (string.IsNullOrWhiteSpace(html))
            return Array.Empty<IomCatalogItem>();

        var items = new List<IomCatalogItem>();
        int seq = 0;

        foreach (Match match in ScriptTagRegex().Matches(html))
        {
            var jsonBlock = match.Groups["json"].Value.Trim();
            if (string.IsNullOrWhiteSpace(jsonBlock))
                continue;

            try
            {
                using var doc = JsonDocument.Parse(jsonBlock, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });

                CollectEvents(doc.RootElement, source, items, ref seq);
            }
            catch (JsonException)
            {
                // Ignore malformed JSON-LD blocks on third-party pages and continue extracting others.
            }
        }

        return items;
    }

    private static void CollectEvents(JsonElement element, IomEventSource source, List<IomCatalogItem> results, ref int seq)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
                CollectEvents(child, source, results, ref seq);
            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
            return;

        if (element.TryGetProperty("@graph", out var graph))
        {
            CollectEvents(graph, source, results, ref seq);
        }

        if (TryGetEventType(element, out var schemaType))
        {
            var mapped = MapEventObject(element, schemaType!, source, ++seq);
            if (mapped is not null)
                results.Add(mapped);
        }
    }

    private static bool TryGetEventType(JsonElement obj, out string? eventType)
    {
        eventType = null;
        if (!obj.TryGetProperty("@type", out var typeProp))
            return false;

        if (typeProp.ValueKind == JsonValueKind.String)
        {
            var val = typeProp.GetString();
            if (IsEventTypeName(val))
            {
                eventType = val;
                return true;
            }
        }
        else if (typeProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in typeProp.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.String && IsEventTypeName(entry.GetString()))
                {
                    eventType = entry.GetString();
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsEventTypeName(string? typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
            return false;

        var trimmed = typeName.Trim();
        return trimmed.Equals("Event", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith("Event", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Festival", StringComparison.OrdinalIgnoreCase);
    }

    private static IomCatalogItem? MapEventObject(JsonElement obj, string schemaType, IomEventSource source, int seq)
    {
        var eventStatus = TryGetString(obj, "eventStatus");
        if (!string.IsNullOrWhiteSpace(eventStatus) &&
            (eventStatus.Contains("EventCancelled", StringComparison.OrdinalIgnoreCase) ||
             eventStatus.Contains("EventPostponed", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var rawName = TryGetString(obj, "name");
        if (string.IsNullOrWhiteSpace(rawName))
            return null;

        var rawStart = TryGetString(obj, "startDate");
        if (string.IsNullOrWhiteSpace(rawStart) ||
            !DateTimeOffset.TryParse(rawStart, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start))
        {
            return null;
        }

        DateTimeOffset? end = null;
        var rawEnd = TryGetString(obj, "endDate")?.Trim();
        if (!string.IsNullOrWhiteSpace(rawEnd) &&
            DateTimeOffset.TryParse(rawEnd, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedEnd))
        {
            // Date-only endDate (e.g. "2027-02-27") parses at 00:00:00, which can be earlier than startDate on the same day.
            if (rawEnd.Length <= 10 && parsedEnd.Date == start.Date && parsedEnd < start)
            {
                parsedEnd = new DateTimeOffset(parsedEnd.Year, parsedEnd.Month, parsedEnd.Day, 23, 59, 0, start.Offset);
            }

            if (parsedEnd >= start)
                end = parsedEnd;
        }

        var name = CleanHtml(rawName);
        var description = CleanHtml(TryGetString(obj, "description"));
        var url = TryGetString(obj, "url") ?? source.Url;

        string? venue = source.DefaultVenue;
        string? town = source.DefaultTown;
        double? lat = null;
        double? lon = null;

        if (obj.TryGetProperty("location", out var loc))
        {
            ExtractLocation(loc, ref venue, ref town, ref lat, ref lon);
        }

        var priceTier = ExtractPriceTier(obj, source.DefaultPriceTier);
        var category = InferCategory(schemaType, source.DefaultCategory);

        var tags = new List<string>();
        if (source.DefaultTags is not null)
            tags.AddRange(source.DefaultTags);

        if (schemaType.Equals("SportsEvent", StringComparison.OrdinalIgnoreCase))
            tags.Add("sports");
        else if (schemaType.Equals("MusicEvent", StringComparison.OrdinalIgnoreCase))
            tags.Add("live-music");
        else if (schemaType.Equals("Festival", StringComparison.OrdinalIgnoreCase))
            tags.Add("festival");

        if (string.Equals(priceTier, "Free", StringComparison.OrdinalIgnoreCase))
            tags.Add("free-entry");

        var externalId = TryGetString(obj, "@id")
            ?? TryGetString(obj, "identifier")
            ?? $"{name}-{start:yyyyMMdd}-{seq}";

        return new IomCatalogItem
        {
            ExternalId = externalId,
            Name = name,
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

    private static void ExtractLocation(
        JsonElement loc,
        ref string? venue,
        ref string? town,
        ref double? lat,
        ref double? lon)
    {
        if (loc.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in loc.EnumerateArray())
            {
                ExtractLocation(entry, ref venue, ref town, ref lat, ref lon);
                if (lat.HasValue && lon.HasValue)
                    break;
            }
            return;
        }

        if (loc.ValueKind == JsonValueKind.String)
        {
            var text = loc.GetString()?.Trim();
            if (!string.IsNullOrWhiteSpace(text))
                venue = text;
            return;
        }

        if (loc.ValueKind != JsonValueKind.Object)
            return;

        var locName = TryGetString(loc, "name");
        if (!string.IsNullOrWhiteSpace(locName))
            venue = CleanHtml(locName);

        if (loc.TryGetProperty("address", out var addr))
        {
            if (addr.ValueKind == JsonValueKind.Object)
            {
                var locality = TryGetString(addr, "addressLocality");
                if (!string.IsNullOrWhiteSpace(locality))
                    town = locality.Trim();
            }
            else if (addr.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(town))
            {
                var addrText = addr.GetString();
                if (!string.IsNullOrWhiteSpace(addrText) && IomGeoLookup.TryResolve(addrText, null, out _))
                    venue ??= addrText.Trim();
            }
        }

        if (loc.TryGetProperty("geo", out var geo) && geo.ValueKind == JsonValueKind.Object)
        {
            if (TryGetDouble(geo, "latitude", out var gLat) && TryGetDouble(geo, "longitude", out var gLon))
            {
                lat = gLat;
                lon = gLon;
            }
        }
    }

    private static string ExtractPriceTier(JsonElement obj, string? defaultTier)
    {
        if (obj.TryGetProperty("isAccessibleForFree", out var freeEl) && freeEl.ValueKind == JsonValueKind.True)
            return "Free";

        if (obj.TryGetProperty("offers", out var offers))
        {
            var offerObj = offers.ValueKind == JsonValueKind.Array && offers.GetArrayLength() > 0
                ? offers[0]
                : offers;

            if (offerObj.ValueKind == JsonValueKind.Object && TryGetDouble(offerObj, "price", out var price))
            {
                return price switch
                {
                    <= 0.0 => "Free",
                    <= 15.0 => "Budget",
                    <= 40.0 => "Moderate",
                    <= 100.0 => "Expensive",
                    _ => "Luxury"
                };
            }
        }

        return defaultTier ?? "Free";
    }

    private static string InferCategory(string schemaType, string defaultCategory)
    {
        if (!string.Equals(defaultCategory, "Event", StringComparison.OrdinalIgnoreCase))
            return defaultCategory;

        return schemaType.Trim() switch
        {
            var t when t.Equals("SportsEvent", StringComparison.OrdinalIgnoreCase) => "Sports",
            var t when t.Equals("MusicEvent", StringComparison.OrdinalIgnoreCase) => "Live Music",
            var t when t.Equals("TheaterEvent", StringComparison.OrdinalIgnoreCase) => "Arts & Culture",
            var t when t.Equals("ComedyEvent", StringComparison.OrdinalIgnoreCase) => "Comedy",
            var t when t.Equals("Festival", StringComparison.OrdinalIgnoreCase) => "Festival",
            var t when t.Equals("FoodEvent", StringComparison.OrdinalIgnoreCase) => "Food & Drink",
            _ => defaultCategory
        };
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

    internal static string CleanHtml(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var stripped = HtmlTagRegex().Replace(text, " ");
        var decoded = WebUtility.HtmlDecode(stripped);
        return WhitespaceRegex().Replace(decoded, " ").Trim();
    }

    [GeneratedRegex(@"<script[^>]*type\s*=\s*[""']application/ld\+json[""'][^>]*>(?<json>.*?)</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptTagRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
