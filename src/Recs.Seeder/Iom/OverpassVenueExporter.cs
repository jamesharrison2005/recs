using System.Globalization;
using System.Text.Json;
using Recs.Domain.ValueObjects;

namespace Recs.Seeder.Iom;

/// <summary>
/// Exports real Isle of Man hospitality venues from the OpenStreetMap Overpass API
/// into the canonical <see cref="IomCatalogDocument"/> JSON format.
/// </summary>
public static class OverpassVenueExporter
{
    public const string DefaultEndpoint = "https://overpass-api.de/api/interpreter";
    public const string FallbackEndpoint = "https://overpass.private.coffee/api/interpreter";

    public const string IsleOfManVenuesQuery = """
        [out:json][timeout:30];
        (
          node["amenity"~"^(restaurant|pub|bar|cafe|fast_food)$"][!"disused"][!"abandoned"][!"closed"][!"disused:amenity"][!"abandoned:amenity"][!"demolished:amenity"](54.03,-4.86,54.44,-4.29);
          way["amenity"~"^(restaurant|pub|bar|cafe|fast_food)$"][!"disused"][!"abandoned"][!"closed"][!"disused:amenity"][!"abandoned:amenity"][!"demolished:amenity"](54.03,-4.86,54.44,-4.29);
          relation["amenity"~"^(restaurant|pub|bar|cafe|fast_food)$"][!"disused"][!"abandoned"][!"closed"][!"disused:amenity"][!"abandoned:amenity"][!"demolished:amenity"](54.03,-4.86,54.44,-4.29);
        );
        out center tags;
        """;

    public const string IsleOfManActivitiesQuery = """
        [out:json][timeout:30];
        (
          node["leisure"~"^(sports_centre|swimming_pool|golf_course|marina|fitness_centre|climbing|nature_reserve|water_park|track|bowling_alley|miniature_golf|horse_riding|skate_park|stadium)$"]["name"][!"disused"][!"abandoned"][!"closed"](54.03,-4.86,54.44,-4.29);
          way["leisure"~"^(sports_centre|swimming_pool|golf_course|marina|fitness_centre|climbing|nature_reserve|water_park|track|bowling_alley|miniature_golf|horse_riding|skate_park|stadium)$"]["name"][!"disused"][!"abandoned"][!"closed"](54.03,-4.86,54.44,-4.29);
          node["tourism"~"^(museum|gallery|viewpoint|zoo|theme_park)$"]["name"][!"disused"][!"abandoned"][!"closed"](54.03,-4.86,54.44,-4.29);
          way["tourism"~"^(museum|gallery|viewpoint|zoo|theme_park)$"]["name"][!"disused"][!"abandoned"][!"closed"](54.03,-4.86,54.44,-4.29);
          node["sport"~"^(cycling|bmx|surfing|kayaking|climbing|sailing|rowing|swimming|golf|tennis|squash|badminton|archery|equestrian|diving|scuba_diving|paddleboarding)$"]["name"][!"disused"][!"abandoned"][!"closed"](54.03,-4.86,54.44,-4.29);
          way["sport"~"^(cycling|bmx|surfing|kayaking|climbing|sailing|rowing|swimming|golf|tennis|squash|badminton|archery|equestrian|diving|scuba_diving|paddleboarding)$"]["name"][!"disused"][!"abandoned"][!"closed"](54.03,-4.86,54.44,-4.29);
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
        var rawJson = await PostOverpassQueryAsync(IsleOfManVenuesQuery, httpClient, endpoint, cancellationToken);
        var document = ParseOverpassJson(rawJson);
        await WriteDocumentAsync(outputPath, document, cancellationToken);
        return document;
    }

    public static async Task<IomCatalogDocument> FetchAndWriteActivitiesAsync(
        string outputPath,
        HttpClient? httpClient = null,
        string endpoint = DefaultEndpoint,
        CancellationToken cancellationToken = default)
    {
        var rawJson = await PostOverpassQueryAsync(IsleOfManActivitiesQuery, httpClient, endpoint, cancellationToken);
        var document = ParseOverpassActivitiesJson(rawJson);
        await WriteDocumentAsync(outputPath, document, cancellationToken);
        return document;
    }

    private static async Task<string> PostOverpassQueryAsync(
        string query,
        HttpClient? httpClient,
        string endpoint,
        CancellationToken cancellationToken)
    {
        var ownsClient = httpClient is null;
        var client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        try
        {
            if (client.DefaultRequestHeaders.UserAgent.Count == 0)
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Recs-IOM-Seeder/1.0 (+https://github.com/jamesharrison2005/Recs)");
            }

            var endpoints = endpoint.Equals(DefaultEndpoint, StringComparison.OrdinalIgnoreCase)
                ? new[] { DefaultEndpoint, FallbackEndpoint }
                : new[] { endpoint };

            Exception? lastError = null;
            foreach (var candidate in endpoints)
            {
                try
                {
                    using var content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["data"] = query
                    });

                    using var response = await client.PostAsync(candidate, content, cancellationToken);
                    response.EnsureSuccessStatusCode();
                    var body = await response.Content.ReadAsStringAsync(cancellationToken);
                    if (string.IsNullOrWhiteSpace(body) || !body.TrimStart().StartsWith('{'))
                        throw new InvalidOperationException($"Overpass endpoint '{candidate}' returned non-JSON response.");
                    return body;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    lastError = ex;
                }
            }

            throw lastError ?? new HttpRequestException("Overpass API request failed.");
        }
        finally
        {
            if (ownsClient)
                client.Dispose();
        }
    }

    private static async Task WriteDocumentAsync(string outputPath, IomCatalogDocument document, CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var serialized = JsonSerializer.Serialize(document, WriteOptions);
        await File.WriteAllTextAsync(outputPath, serialized, cancellationToken);
    }

    public static IomCatalogDocument ParseOverpassJson(string rawJson, DateTimeOffset? generatedAt = null)
    {
        var now = generatedAt ?? DateTimeOffset.UtcNow;
        using var doc = JsonDocument.Parse(rawJson);
        var items = new List<IomCatalogItem>();
        var seenExternalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!doc.RootElement.TryGetProperty("elements", out var elements) ||
            elements.ValueKind != JsonValueKind.Array)
        {
            return new IomCatalogDocument
            {
                Source = "osm-overpass",
                GeneratedAt = now,
                Items = items
            };
        }

        foreach (var el in elements.EnumerateArray())
        {
            if (!el.TryGetProperty("tags", out var tagsEl) || tagsEl.ValueKind != JsonValueKind.Object)
                continue;

            if (IsClosedOrDisused(tagsEl, now))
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

            var externalId = $"{osmType}-{osmId}";
            if (!seenExternalIds.Add(externalId))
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
                ExternalId = externalId,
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
            GeneratedAt = now,
            Items = DeduplicateNearbyByName(items, maxDistanceKm: 0.15)
        };
    }

    public static IomCatalogDocument ParseOverpassActivitiesJson(string rawJson, DateTimeOffset? generatedAt = null)
    {
        var now = generatedAt ?? DateTimeOffset.UtcNow;
        using var doc = JsonDocument.Parse(rawJson);
        var items = new List<IomCatalogItem>();
        var seenExternalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!doc.RootElement.TryGetProperty("elements", out var elements) ||
            elements.ValueKind != JsonValueKind.Array)
        {
            return new IomCatalogDocument
            {
                Source = "osm-activities",
                GeneratedAt = now,
                Items = items
            };
        }

        foreach (var el in elements.EnumerateArray())
        {
            if (!el.TryGetProperty("tags", out var tagsEl) || tagsEl.ValueKind != JsonValueKind.Object)
                continue;

            if (IsClosedOrDisused(tagsEl, now) || IsPrivateAccess(tagsEl))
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

            var externalId = $"{osmType}-{osmId}";
            if (!seenExternalIds.Add(externalId))
                continue;

            var leisure = TryGetString(tagsEl, "leisure");
            var tourism = TryGetString(tagsEl, "tourism");
            var rawSport = TryGetString(tagsEl, "sport");
            var sports = SplitMultiValue(rawSport);
            var fee = TryGetString(tagsEl, "fee");

            var town = TryGetString(tagsEl, "addr:city")
                ?? TryGetString(tagsEl, "addr:town")
                ?? TryGetString(tagsEl, "addr:village")
                ?? IomGeoLookup.FindNearestTown(lat, lon);
            var street = TryGetString(tagsEl, "addr:street");
            var website = TryGetString(tagsEl, "website") ?? TryGetString(tagsEl, "contact:website");
            var openingHours = TryGetString(tagsEl, "opening_hours");
            var osmDescription = TryGetString(tagsEl, "description");

            var category = MapActivityCategory(leisure, tourism, sports);
            var tags = new List<string> { "activity" };

            if (!string.IsNullOrWhiteSpace(leisure))
                tags.Add(leisure.Replace('_', ' ').ToLowerInvariant());
            if (!string.IsNullOrWhiteSpace(tourism))
                tags.Add(tourism.Replace('_', ' ').ToLowerInvariant());
            tags.AddRange(sports.Select(s => s.ToLowerInvariant()));

            if (category.Equals("Outdoor & Walking", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("outdoor");
                tags.Add("walking");
            }
            else if (category.Equals("Watersports", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("outdoor");
                tags.Add("watersports");
            }
            else if (category.Equals("Cycling", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("outdoor");
                tags.Add("cycling");
            }
            else if (category.Equals("Heritage & Museums", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("heritage");
                tags.Add("indoor");
            }

            if (string.Equals(fee, "no", StringComparison.OrdinalIgnoreCase))
                tags.Add("free-entry");

            if (!string.IsNullOrWhiteSpace(town))
                tags.Add(town.Trim().ToLowerInvariant());

            var descParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(osmDescription))
                descParts.Add(osmDescription.Trim());
            if (!string.IsNullOrWhiteSpace(street))
                descParts.Add(street.Trim());
            if (!string.IsNullOrWhiteSpace(openingHours))
                descParts.Add($"Hours: {openingHours.Trim()}");

            items.Add(new IomCatalogItem
            {
                ExternalId = externalId,
                Name = name.Trim(),
                Type = "Activity",
                Category = category,
                PriceTier = InferActivityPriceTier(leisure, tourism, fee),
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
            Source = "osm-activities",
            GeneratedAt = now,
            Items = DeduplicateNearbyByName(items, maxDistanceKm: 0.15)
        };
    }

    private static List<IomCatalogItem> DeduplicateNearbyByName(List<IomCatalogItem> items, double maxDistanceKm)
    {
        var kept = new List<IomCatalogItem>(items.Count);

        foreach (var group in items.GroupBy(i => i.Name.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var ranked = group
                .OrderByDescending(i => string.IsNullOrWhiteSpace(i.SourceUrl) ? 0 : 1)
                .ThenByDescending(i => i.Tags?.Count ?? 0)
                .ThenByDescending(i => i.Description?.Length ?? 0)
                .ThenBy(i => i.ExternalId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var groupKept = new List<IomCatalogItem>();
            foreach (var candidate in ranked)
            {
                bool isNearDuplicate = false;
                if (candidate.Latitude.HasValue && candidate.Longitude.HasValue)
                {
                    var candLoc = new GeoLocation(candidate.Latitude.Value, candidate.Longitude.Value);
                    foreach (var existing in groupKept)
                    {
                        if (existing.Latitude.HasValue && existing.Longitude.HasValue)
                        {
                            var existLoc = new GeoLocation(existing.Latitude.Value, existing.Longitude.Value);
                            if (candLoc.DistanceToKm(existLoc) <= maxDistanceKm)
                            {
                                isNearDuplicate = true;
                                break;
                            }
                        }
                    }
                }

                if (!isNearDuplicate)
                    groupKept.Add(candidate);
            }

            kept.AddRange(groupKept);
        }

        return kept
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.ExternalId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static bool IsClosedOrDisused(JsonElement tagsEl, DateTimeOffset now)
    {
        if (IsAffirmative(TryGetString(tagsEl, "disused")) ||
            IsAffirmative(TryGetString(tagsEl, "abandoned")) ||
            IsAffirmative(TryGetString(tagsEl, "ruins")) ||
            IsAffirmative(TryGetString(tagsEl, "closed")) ||
            IsAffirmative(TryGetString(tagsEl, "demolished")))
        {
            return true;
        }

        var openingHours = TryGetString(tagsEl, "opening_hours")?.Trim();
        if (!string.IsNullOrWhiteSpace(openingHours) &&
            (openingHours.Equals("off", StringComparison.OrdinalIgnoreCase) ||
             openingHours.Equals("closed", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var endDateRaw = TryGetString(tagsEl, "end_date")?.Trim();
        if (!string.IsNullOrWhiteSpace(endDateRaw) &&
            DateTimeOffset.TryParse(endDateRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var endDate) &&
            endDate < now)
        {
            return true;
        }

        // Check OSM lifecycle prefixes that directly indicate the primary feature is no longer operating.
        foreach (var prop in tagsEl.EnumerateObject())
        {
            if (prop.Name.StartsWith("disused:amenity", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.StartsWith("abandoned:amenity", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.StartsWith("demolished:amenity", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.StartsWith("closed:amenity", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.StartsWith("disused:leisure", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.StartsWith("abandoned:leisure", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.StartsWith("closed:leisure", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.StartsWith("disused:tourism", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.StartsWith("abandoned:tourism", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var note = TryGetString(tagsEl, "note") ?? TryGetString(tagsEl, "fixme");
        if (!string.IsNullOrWhiteSpace(note) &&
            (note.Contains("permanently closed", StringComparison.OrdinalIgnoreCase) ||
             note.Contains("shut down", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static bool IsPrivateAccess(JsonElement tagsEl)
    {
        var access = TryGetString(tagsEl, "access")?.Trim();
        return !string.IsNullOrWhiteSpace(access) &&
               (access.Equals("private", StringComparison.OrdinalIgnoreCase) ||
                access.Equals("no", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsAffirmative(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        (value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
         value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
         value.Equals("1", StringComparison.OrdinalIgnoreCase));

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

    private static List<string> SplitCuisines(string? raw) => SplitMultiValue(raw);

    private static List<string> SplitMultiValue(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new List<string>();

        return raw.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.Replace('_', ' '))
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string MapActivityCategory(string? leisure, string? tourism, List<string> sports)
    {
        if (sports.Any(s => s.Equals("cycling", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("bmx", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("mtb", StringComparison.OrdinalIgnoreCase)))
            return "Cycling";

        if (string.Equals(leisure, "marina", StringComparison.OrdinalIgnoreCase) ||
            sports.Any(s => s.Equals("surfing", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("kayaking", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("sailing", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("rowing", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("paddleboarding", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("diving", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("scuba diving", StringComparison.OrdinalIgnoreCase)))
            return "Watersports";

        if (string.Equals(leisure, "swimming_pool", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leisure, "water_park", StringComparison.OrdinalIgnoreCase) ||
            sports.Any(s => s.Equals("swimming", StringComparison.OrdinalIgnoreCase)))
            return "Swimming";

        if (string.Equals(leisure, "golf_course", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leisure, "miniature_golf", StringComparison.OrdinalIgnoreCase) ||
            sports.Any(s => s.Equals("golf", StringComparison.OrdinalIgnoreCase)))
            return "Golf";

        if (string.Equals(leisure, "climbing", StringComparison.OrdinalIgnoreCase) ||
            sports.Any(s => s.Equals("climbing", StringComparison.OrdinalIgnoreCase)))
            return "Climbing";

        if (string.Equals(leisure, "sports_centre", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leisure, "fitness_centre", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leisure, "stadium", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leisure, "track", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leisure, "skate_park", StringComparison.OrdinalIgnoreCase) ||
            sports.Count > 0)
            return "Sports & Fitness";

        if (string.Equals(leisure, "nature_reserve", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leisure, "horse_riding", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tourism, "viewpoint", StringComparison.OrdinalIgnoreCase))
            return "Outdoor & Walking";

        if (string.Equals(tourism, "museum", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tourism, "gallery", StringComparison.OrdinalIgnoreCase))
            return "Heritage & Museums";

        if (string.Equals(tourism, "attraction", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tourism, "zoo", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tourism, "theme_park", StringComparison.OrdinalIgnoreCase))
            return "Attractions";

        return "Activity";
    }

    private static string InferActivityPriceTier(string? leisure, string? tourism, string? fee)
    {
        if (string.Equals(fee, "no", StringComparison.OrdinalIgnoreCase))
            return "Free";

        if (string.Equals(leisure, "nature_reserve", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leisure, "skate_park", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tourism, "viewpoint", StringComparison.OrdinalIgnoreCase))
            return "Free";

        if (string.Equals(leisure, "golf_course", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leisure, "marina", StringComparison.OrdinalIgnoreCase))
            return "Moderate";

        return "Budget";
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
