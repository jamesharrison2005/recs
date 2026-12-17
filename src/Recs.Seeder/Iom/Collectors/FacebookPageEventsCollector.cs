using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Recs.Domain.Enums;

namespace Recs.Seeder.Iom.Collectors;

public sealed class FacebookPagesRegistry
{
    [JsonPropertyName("pages")]
    public List<FacebookPageConfig> Pages { get; init; } = new();
}

public sealed class FacebookPageConfig
{
    [JsonPropertyName("pageId")]
    public string PageId { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Name of the environment variable holding the opt-in Page Access Token granted by the
    /// Facebook Page Admin via Meta OAuth (never commit tokens to Git).
    /// </summary>
    [JsonPropertyName("tokenEnvVar")]
    public string TokenEnvVar { get; init; } = string.Empty;

    [JsonPropertyName("defaultCategory")]
    public string DefaultCategory { get; init; } = "Sports";

    [JsonPropertyName("defaultTown")]
    public string DefaultTown { get; init; } = "Douglas";

    [JsonPropertyName("defaultVenue")]
    public string? DefaultVenue { get; init; }

    [JsonPropertyName("defaultTags")]
    public List<string>? DefaultTags { get; init; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; } = false;
}

/// <summary>
/// Sanctioned Meta Graph API collector for opt-in Isle of Man club/venue Facebook Pages
/// (<c>GET https://graph.facebook.com/v21.0/{page-id}/events</c>).
/// Automatically skips cancelled (<c>is_canceled: true</c>) and online-only events.
/// </summary>
public sealed class FacebookPageEventsCollector
{
    private const string GraphApiBase = "https://graph.facebook.com/v21.0";
    private const string EventFields = "id,name,description,start_time,end_time,place,is_canceled,is_online,ticket_uri";

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly Func<string, string?> _tokenResolver;

    public FacebookPageEventsCollector(
        HttpClient httpClient,
        TimeProvider? timeProvider = null,
        Func<string, string?>? tokenResolver = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _tokenResolver = tokenResolver ?? Environment.GetEnvironmentVariable;
    }

    public static async Task<FacebookPagesRegistry> LoadRegistryAsync(string path, CancellationToken cancellationToken = default)
    {
        var json = await File.ReadAllTextAsync(path, cancellationToken);
        return JsonSerializer.Deserialize<FacebookPagesRegistry>(json, ReadOptions) ?? new FacebookPagesRegistry();
    }

    public async Task<(IomCatalogDocument Document, CollectionRunSummary Summary)> CollectAsync(
        FacebookPagesRegistry registry,
        string? outputPath = null,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var outcomes = new List<SourceCollectionOutcome>();
        var rawEvents = new List<IomCatalogItem>();

        foreach (var page in registry.Pages.Where(p => p.Enabled && !string.IsNullOrWhiteSpace(p.PageId)))
        {
            var sourceId = $"fb-{page.PageId.Trim()}";
            var token = string.IsNullOrWhiteSpace(page.TokenEnvVar) ? null : _tokenResolver(page.TokenEnvVar.Trim());
            if (string.IsNullOrWhiteSpace(token))
            {
                outcomes.Add(new SourceCollectionOutcome(sourceId, page.Name, 0, false, $"Missing env var '{page.TokenEnvVar}'"));
                continue;
            }

            try
            {
                var url = $"{GraphApiBase}/{Uri.EscapeDataString(page.PageId.Trim())}/events?fields={EventFields}&time_filter=upcoming&access_token={Uri.EscapeDataString(token.Trim())}";
                using var resp = await _httpClient.GetAsync(url, cancellationToken);
                if (!resp.IsSuccessStatusCode)
                {
                    outcomes.Add(new SourceCollectionOutcome(sourceId, page.Name, 0, false, $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}"));
                    continue;
                }

                var payload = await resp.Content.ReadAsStringAsync(cancellationToken);
                var extracted = ParseGraphEventsJson(payload, page, now);
                rawEvents.AddRange(extracted);
                outcomes.Add(new SourceCollectionOutcome(sourceId, page.Name, extracted.Count, false, null));
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                outcomes.Add(new SourceCollectionOutcome(sourceId, page.Name, 0, false, $"{ex.GetType().Name}: {ex.Message}"));
            }
        }

        var processed = EventDeduplicatorAndEnricher.Process(rawEvents, utcNow: now);
        var document = new IomCatalogDocument
        {
            Source = "iom-facebook",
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

    public static IReadOnlyList<IomCatalogItem> ParseGraphEventsJson(
        string json,
        FacebookPageConfig page,
        DateTimeOffset? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<IomCatalogItem>();

        var now = utcNow ?? DateTimeOffset.UtcNow;
        var results = new List<IomCatalogItem>();

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var ev in dataEl.EnumerateArray())
        {
            if (ev.TryGetProperty("is_canceled", out var cancEl) && cancEl.ValueKind == JsonValueKind.True)
                continue;

            if (ev.TryGetProperty("is_online", out var onlineEl) && onlineEl.ValueKind == JsonValueKind.True)
                continue;

            var id = TryGetString(ev, "id");
            var name = TryGetString(ev, "name");
            var rawStart = TryGetString(ev, "start_time");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(rawStart))
                continue;

            if (!DateTimeOffset.TryParse(rawStart, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start))
                continue;

            DateTimeOffset? end = null;
            var rawEnd = TryGetString(ev, "end_time");
            if (!string.IsNullOrWhiteSpace(rawEnd) &&
                DateTimeOffset.TryParse(rawEnd, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedEnd) &&
                parsedEnd >= start)
            {
                end = parsedEnd;
            }

            string? venue = page.DefaultVenue;
            string? town = page.DefaultTown;
            double? lat = null;
            double? lon = null;

            if (ev.TryGetProperty("place", out var placeEl) && placeEl.ValueKind == JsonValueKind.Object)
            {
                var placeName = TryGetString(placeEl, "name");
                if (!string.IsNullOrWhiteSpace(placeName))
                    venue = placeName.Trim();

                if (placeEl.TryGetProperty("location", out var locEl) && locEl.ValueKind == JsonValueKind.Object)
                {
                    var city = TryGetString(locEl, "city");
                    if (!string.IsNullOrWhiteSpace(city))
                        town = city.Trim();

                    if (locEl.TryGetProperty("latitude", out var latEl) && latEl.TryGetDouble(out var pLat) &&
                        locEl.TryGetProperty("longitude", out var lonEl) && lonEl.TryGetDouble(out var pLon))
                    {
                        lat = pLat;
                        lon = pLon;
                    }
                }
            }

            var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "facebook-event" };
            if (page.DefaultTags is not null)
                tags.UnionWith(page.DefaultTags);

            var ticketUri = TryGetString(ev, "ticket_uri");
            var url = !string.IsNullOrWhiteSpace(ticketUri)
                ? ticketUri.Trim()
                : $"https://www.facebook.com/events/{id.Trim()}";

            results.Add(new IomCatalogItem
            {
                ExternalId = $"fb-{id.Trim()}",
                Name = name.Trim(),
                Type = nameof(ItemType.Event),
                Category = page.DefaultCategory,
                PriceTier = string.IsNullOrWhiteSpace(ticketUri) ? "Free" : "Budget",
                Latitude = lat,
                Longitude = lon,
                Venue = venue,
                Town = town,
                Tags = tags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
                Description = TryGetString(ev, "description")?.Trim(),
                EventStart = start,
                EventEnd = end ?? start.AddHours(2),
                SourceUrl = url,
                IsActive = true,
                VerificationStatus = nameof(VerificationStatus.VerifiedOrganiser),
                ConfidenceScore = 0.98f,
                SourceName = $"Facebook Page: {page.Name}",
                LastVerifiedAt = now
            });
        }

        return results;
    }

    private static string? TryGetString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;
}
