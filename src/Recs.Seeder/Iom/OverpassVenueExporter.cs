using System.Globalization;
using System.Text.Json;

namespace Recs.Seeder.Iom;

/// <summary>
/// Exports real Isle of Man hospitality venues from the OpenStreetMap Overpass API
/// into the canonical <see cref="IomCatalogDocument"/> JSON format.
/// </summary>
public static class OverpassVenueExporter
{
    public const string DefaultEndpoint = "https://overpass-api.de/api/interpreter";

    public const string IsleOfManVenuesQuery = """
        [out:json][timeout:30];
        area["name"="Isle of Man"]->.iom;
        (
          node["amenity"~"^(restaurant|pub|bar|cafe|fast_food)$"](area.iom);
          way["amenity"~"^(restaurant|pub|bar|cafe|fast_food)$"](area.iom);
          relation["amenity"~"^(restaurant|pub|bar|cafe|fast_food)$"](area.iom);
        );
        out center tags;
        """;

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true
    };

    public static async Task<IomCatalogDocument> FetchAndWriteAsync(
        string outputPath,
        HttpClient? httpClient = null,
        string endpoint = DefaultEndpoint,
        CancellationToken cancellationToken = default)
    {
        var ownsClient = httpClient is null;
        var client = httpClient ?? new HttpClient();
        try
        {
            if (client.DefaultRequestHeaders.UserAgent.Count == 0)
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Recs-IOM-Seeder/1.0 (+https://github.com/jamesharrison2005/Recs)");
            }

            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["data"] = IsleOfManVenuesQuery
            });

            using var response = await client.PostAsync(endpoint, content, cancellationToken);
            response.EnsureSuccessStatusCode();

            var rawJson = await response.Content.ReadAsStringAsync(cancellationToken);
            var document = ParseOverpassJson(rawJson);

            var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var serialized = JsonSerializer.Serialize(document, WriteOptions);
            await File.WriteAllTextAsync(outputPath, serialized, cancellationToken);

            return document;
        }
        finally
        {
            if (ownsClient)
                client.Dispose();
        }
    }

    public static IomCatalogDocument ParseOverpassJson(string rawJson, DateTimeOffset? generatedAt = null)
    {
        using var doc = JsonDocument.Parse(rawJson);
        var items = new List<IomCatalogItem>();

        if (!doc.RootElement.TryGetProperty("elements", out var elements) ||
            elements.ValueKind != JsonValueKind.Array)
        {
            return new IomCatalogDocument
            {
                Source = "osm-overpass",
                GeneratedAt = generatedAt ?? DateTimeOffset.UtcNow,
                Items = items
            };
        }

        foreach (var el in elements.EnumerateArray())
        {
            if (!el.TryGetProperty("tags", out var tagsEl) || tagsEl.ValueKind != JsonValueKind.Object)
                continue;

            var name = TryGetString(tagsEl, "name");
            if (string.IsNullOrWhiteSpace(name))
                continue;

            if (!TryExtractCoordinates(el, out var lat, out var lon))
                continue;

            if (!IomGeoLookup.IsWithinIsleOfMan(lat, lon))
                continue;

            var osmType = TryGetString(el, "type") ?? "node";
            var osmId = el.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number
                ? idEl.GetInt64().ToString(CultureInfo.InvariantCulture)
                : null;
            if (string.IsNullOrWhiteSpace(osmId))
                continue;

            var amenity = TryGetString(tagsEl, "amenity") ?? "restaurant";
            var rawCuisine = TryGetString(tagsEl, "cuisine");
            var cuisines = SplitCuisines(rawCuisine);
            var town = TryGetString(tagsEl, "addr:city")
                ?? TryGetString(tagsEl, "addr:town")
                ?? TryGetString(tagsEl, "addr:village")
                ?? IomGeoLookup.FindNearestTown(lat, lon);
            var street = TryGetString(tagsEl, "addr:street");
            var website = TryGetString(tagsEl, "website") ?? TryGetString(tagsEl, "contact:website");
            var openingHours = TryGetString(tagsEl, "opening_hours");

            var category = cuisines.Count > 0
                ? ToTitleCase(cuisines[0])
                : MapAmenityToCategory(amenity);

            var tags = new List<string> { amenity.Replace('_', ' ').ToLowerInvariant() };
            tags.AddRange(cuisines.Select(c => c.ToLowerInvariant()));
            if (!string.IsNullOrWhiteSpace(town))
                tags.Add(town.Trim().ToLowerInvariant());

            var descParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(street))
                descParts.Add(street.Trim());
            if (!string.IsNullOrWhiteSpace(openingHours))
                descParts.Add($"Hours: {openingHours.Trim()}");

            items.Add(new IomCatalogItem
            {
                ExternalId = $"{osmType}-{osmId}",
                Name = name.Trim(),
                Type = "Restaurant",
                Category = category,
                PriceTier = InferPriceTier(amenity),
                Latitude = Math.Round(lat, 6),
                Longitude = Math.Round(lon, 6),
                Town = town.Trim(),
                Tags = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Description = descParts.Count > 0 ? string.Join(" — ", descParts) : null,
                SourceUrl = website?.Trim(),
                IsActive = true
            });
        }

        return new IomCatalogDocument
        {
            Source = "osm-overpass",
            GeneratedAt = generatedAt ?? DateTimeOffset.UtcNow,
            Items = items
                .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.ExternalId, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    private static bool TryExtractCoordinates(JsonElement element, out double lat, out double lon)
    {
        if (element.TryGetProperty("lat", out var latEl) && latEl.ValueKind == JsonValueKind.Number &&
            element.TryGetProperty("lon", out var lonEl) && lonEl.ValueKind == JsonValueKind.Number)
        {
            lat = latEl.GetDouble();
            lon = lonEl.GetDouble();
            return true;
        }

        if (element.TryGetProperty("center", out var centerEl) && centerEl.ValueKind == JsonValueKind.Object &&
            centerEl.TryGetProperty("lat", out var cLat) && cLat.ValueKind == JsonValueKind.Number &&
            centerEl.TryGetProperty("lon", out var cLon) && cLon.ValueKind == JsonValueKind.Number)
        {
            lat = cLat.GetDouble();
            lon = cLon.GetDouble();
            return true;
        }

        lat = 0;
        lon = 0;
        return false;
    }

    private static string? TryGetString(JsonElement obj, string property)
    {
        if (obj.TryGetProperty(property, out var val) && val.ValueKind == JsonValueKind.String)
            return val.GetString();
        return null;
    }

    private static List<string> SplitCuisines(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new List<string>();

        return raw.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.Replace('_', ' '))
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string MapAmenityToCategory(string amenity) => amenity.Trim().ToLowerInvariant() switch
    {
        "pub" => "Pub",
        "bar" => "Bar",
        "cafe" => "Cafe",
        "fast_food" => "Fast Food",
        _ => "Restaurant"
    };

    private static string InferPriceTier(string amenity) => amenity.Trim().ToLowerInvariant() switch
    {
        "fast_food" or "cafe" => "Budget",
        _ => "Moderate"
    };

    private static string ToTitleCase(string value) =>
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value.Trim().ToLowerInvariant());
}
