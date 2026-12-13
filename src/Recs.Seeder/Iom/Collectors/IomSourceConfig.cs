using System.Text.Json.Serialization;

namespace Recs.Seeder.Iom.Collectors;

public sealed class IomSourceRegistry
{
    [JsonPropertyName("sources")]
    public List<IomEventSource> Sources { get; init; } = new();
}

public sealed class IomEventSource
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    /// <summary>
    /// Extraction strategy: "ical", "wp-json", "json-ld", or "auto".
    /// </summary>
    [JsonPropertyName("strategy")]
    public string Strategy { get; init; } = "auto";

    [JsonPropertyName("defaultCategory")]
    public string DefaultCategory { get; init; } = "Event";

    [JsonPropertyName("defaultPriceTier")]
    public string? DefaultPriceTier { get; init; }

    [JsonPropertyName("defaultVenue")]
    public string? DefaultVenue { get; init; }

    [JsonPropertyName("defaultTown")]
    public string? DefaultTown { get; init; }

    [JsonPropertyName("defaultTags")]
    public List<string>? DefaultTags { get; init; }

    /// <summary>
    /// Optional number of paginated pages to fetch (default 1). When &gt; 1, subsequent pages
    /// append <see cref="PageQueryParam"/> (default "p") and stop early when a page yields 0 events.
    /// </summary>
    [JsonPropertyName("maxPages")]
    public int MaxPages { get; init; } = 1;

    [JsonPropertyName("pageQueryParam")]
    public string? PageQueryParam { get; init; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; } = true;
}
