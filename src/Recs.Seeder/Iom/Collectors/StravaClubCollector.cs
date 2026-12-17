using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Recs.Domain.Enums;

namespace Recs.Seeder.Iom.Collectors;

public sealed class StravaClubRegistry
{
    [JsonPropertyName("clubs")]
    public List<StravaClubConfig> Clubs { get; init; } = new();
}

public sealed class StravaClubConfig
{
    [JsonPropertyName("clubId")]
    public long ClubId { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("defaultCategory")]
    public string DefaultCategory { get; init; } = "Cycling";

    [JsonPropertyName("defaultTown")]
    public string DefaultTown { get; init; } = "Douglas";

    [JsonPropertyName("defaultVenue")]
    public string? DefaultVenue { get; init; }

    [JsonPropertyName("defaultTags")]
    public List<string>? DefaultTags { get; init; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; } = true;
}

/// <summary>
/// Sanctioned Strava v3 Club Group Events collector (<c>GET /api/v3/clubs/{id}/group_events</c>).
/// Requires a Strava API bearer token passed via <c>--strava-token</c> or <c>STRAVA_ACCESS_TOKEN</c>.
/// </summary>
public sealed class StravaClubCollector
{
    private const string ApiBase = "https://www.strava.com/api/v3";

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;

    public StravaClubCollector(HttpClient httpClient, TimeProvider? timeProvider = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public static async Task<StravaClubRegistry> LoadRegistryAsync(string path, CancellationToken cancellationToken = default)
    {
        var json = await File.ReadAllTextAsync(path, cancellationToken);
        return JsonSerializer.Deserialize<StravaClubRegistry>(json, ReadOptions) ?? new StravaClubRegistry();
    }

    public async Task<(IomCatalogDocument Document, CollectionRunSummary Summary)> CollectAsync(
        StravaClubRegistry registry,
        string accessToken,
        string? outputPath = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            throw new ArgumentException("Strava API access token is required.", nameof(accessToken));

        var now = _timeProvider.GetUtcNow();
        var outcomes = new List<SourceCollectionOutcome>();
        var rawEvents = new List<IomCatalogItem>();

        foreach (var club in registry.Clubs.Where(c => c.Enabled && c.ClubId > 0))
        {
            var sourceId = $"strava-{club.ClubId}";
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase}/clubs/{club.ClubId}/group_events");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());

                using var resp = await _httpClient.SendAsync(req, cancellationToken);
                if (!resp.IsSuccessStatusCode)
                {
                    outcomes.Add(new SourceCollectionOutcome(sourceId, club.Name, 0, false, $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}"));
                    continue;
                }

                var payload = await resp.Content.ReadAsStringAsync(cancellationToken);
                var extracted = ParseGroupEventsJson(payload, club, now);
                rawEvents.AddRange(extracted);
                outcomes.Add(new SourceCollectionOutcome(sourceId, club.Name, extracted.Count, false, null));
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                outcomes.Add(new SourceCollectionOutcome(sourceId, club.Name, 0, false, $"{ex.GetType().Name}: {ex.Message}"));
            }
        }

        var processed = EventDeduplicatorAndEnricher.Process(rawEvents, utcNow: now);
        var document = new IomCatalogDocument
        {
            Source = "iom-strava",
            GeneratedAt = now,
            Items = processed.ToList()
        };

        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(document, WriteOptions), cancellationToken);
        }

        return (document, new CollectionRunSummary(outcomes, rawEvents.Count, processed.Count, outputPath));
    }

    public static IReadOnlyList<IomCatalogItem> ParseGroupEventsJson(
        string json,
        StravaClubConfig club,
        DateTimeOffset? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<IomCatalogItem>();

        var now = utcNow ?? DateTimeOffset.UtcNow;
        var results = new List<IomCatalogItem>();

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var ev in doc.RootElement.EnumerateArray())
        {
            if (ev.TryGetProperty("private", out var privEl) && privEl.ValueKind == JsonValueKind.True)
                continue;

            var title = TryGetString(ev, "title");
            if (string.IsNullOrWhiteSpace(title))
                continue;

            var id = ev.TryGetProperty("id", out var idEl) ? idEl.ToString() : Guid.NewGuid().ToString("N")[..8];
            var description = TryGetString(ev, "description");
            var address = TryGetString(ev, "address");
            var activityType = TryGetString(ev, "activity_type");
            var category = MapActivityTypeToCategory(activityType, club.DefaultCategory);

            double? lat = null;
            double? lon = null;
            if (ev.TryGetProperty("start_latlng", out var latLng) &&
                latLng.ValueKind == JsonValueKind.Array &&
                latLng.GetArrayLength() == 2 &&
                latLng[0].TryGetDouble(out var pLat) &&
                latLng[1].TryGetDouble(out var pLon))
            {
                lat = pLat;
                lon = pLon;
            }

            var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "strava-club", "outdoor", "participatory" };
            if (club.DefaultTags is not null)
                tags.UnionWith(club.DefaultTags);

            if (category.Equals("Cycling", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("cycling");
                tags.Add("sports");
            }
            else if (category.Equals("Sports", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("running");
                tags.Add("sports");
            }
            else if (category.Equals("Outdoor & Walking", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("walking");
            }

            var occurrences = new List<DateTimeOffset>();
            if (ev.TryGetProperty("upcoming_occurrences", out var occEl) && occEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in occEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String &&
                        DateTimeOffset.TryParse(item.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) &&
                        parsed >= now.AddHours(-2))
                    {
                        occurrences.Add(parsed);
                    }
                }
            }

            foreach (var start in occurrences.OrderBy(d => d).Take(4))
            {
                results.Add(new IomCatalogItem
                {
                    ExternalId = $"strava-{club.ClubId}-{id}-{start:yyyyMMddHHmm}",
                    Name = title.Trim(),
                    Type = nameof(ItemType.Event),
                    Category = category,
                    PriceTier = "Free",
                    Latitude = lat,
                    Longitude = lon,
                    Venue = !string.IsNullOrWhiteSpace(address) ? address.Trim() : club.DefaultVenue,
                    Town = club.DefaultTown,
                    Tags = tags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
                    Description = string.IsNullOrWhiteSpace(description)
                        ? $"Club session hosted by {club.Name} via Strava."
                        : description.Trim(),
                    EventStart = start,
                    EventEnd = start.AddHours(2),
                    SourceUrl = $"https://www.strava.com/clubs/{club.ClubId}/group_events/{id}",
                    IsActive = true,
                    VerificationStatus = nameof(VerificationStatus.VerifiedOrganiser),
                    ConfidenceScore = 0.95f,
                    SourceName = $"Strava Club: {club.Name}",
                    LastVerifiedAt = now
                });
            }
        }

        return results;
    }

    private static string MapActivityTypeToCategory(string? activityType, string fallback) =>
        (activityType ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "ride" or "gravelride" or "mountainbikeride" or "ebikeride" or "cycling" => "Cycling",
            "run" or "trailrun" or "running" => "Sports",
            "walk" or "hike" => "Outdoor & Walking",
            "swim" or "kayaking" or "standuppaddling" => "Watersports",
            _ => fallback
        };

    private static string? TryGetString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;
}
