using System.Text.Json.Serialization;

namespace Recs.Seeder.Iom;

public sealed class IomCatalogDocument
{
    [JsonPropertyName("source")]
    public string Source { get; init; } = "iom";

    [JsonPropertyName("generatedAt")]
    public DateTimeOffset? GeneratedAt { get; init; }

    [JsonPropertyName("items")]
    public List<IomCatalogItem> Items { get; init; } = new();
}

public sealed class IomCatalogItem
{
    [JsonPropertyName("externalId")]
    public string ExternalId { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = "Restaurant";

    [JsonPropertyName("category")]
    public string Category { get; init; } = string.Empty;

    [JsonPropertyName("priceTier")]
    public string? PriceTier { get; init; }

    [JsonPropertyName("latitude")]
    public double? Latitude { get; init; }

    [JsonPropertyName("longitude")]
    public double? Longitude { get; init; }

    [JsonPropertyName("venue")]
    public string? Venue { get; init; }

    [JsonPropertyName("town")]
    public string? Town { get; init; }

    [JsonPropertyName("tags")]
    public List<string>? Tags { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("eventStart")]
    public DateTimeOffset? EventStart { get; init; }

    [JsonPropertyName("eventEnd")]
    public DateTimeOffset? EventEnd { get; init; }

    [JsonPropertyName("sourceUrl")]
    public string? SourceUrl { get; init; }

    [JsonPropertyName("isActive")]
    public bool IsActive { get; init; } = true;

    [JsonPropertyName("verificationStatus")]
    public string? VerificationStatus { get; init; }

    [JsonPropertyName("confidenceScore")]
    public float? ConfidenceScore { get; init; }

    [JsonPropertyName("sourceName")]
    public string? SourceName { get; init; }

    [JsonPropertyName("lastVerifiedAt")]
    public DateTimeOffset? LastVerifiedAt { get; init; }
}

public sealed class IomRecurringDocument
{
    [JsonPropertyName("source")]
    public string Source { get; init; } = "iom-recurring";

    [JsonPropertyName("events")]
    public List<IomRecurringEvent> Events { get; init; } = new();
}

public sealed class IomRecurringEvent
{
    [JsonPropertyName("externalId")]
    public string ExternalId { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; init; } = "Sports";

    [JsonPropertyName("priceTier")]
    public string? PriceTier { get; init; }

    [JsonPropertyName("latitude")]
    public double? Latitude { get; init; }

    [JsonPropertyName("longitude")]
    public double? Longitude { get; init; }

    [JsonPropertyName("venue")]
    public string? Venue { get; init; }

    [JsonPropertyName("town")]
    public string? Town { get; init; }

    [JsonPropertyName("tags")]
    public List<string>? Tags { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("dayOfWeek")]
    public string DayOfWeek { get; init; } = string.Empty;

    [JsonPropertyName("startTimeUtc")]
    public string StartTimeUtc { get; init; } = "09:00";

    [JsonPropertyName("durationMinutes")]
    public int DurationMinutes { get; init; } = 90;

    [JsonPropertyName("sourceUrl")]
    public string? SourceUrl { get; init; }

    [JsonPropertyName("isActive")]
    public bool IsActive { get; init; } = true;

    [JsonPropertyName("verificationStatus")]
    public string? VerificationStatus { get; init; }

    [JsonPropertyName("confidenceScore")]
    public float? ConfidenceScore { get; init; }

    [JsonPropertyName("sourceName")]
    public string? SourceName { get; init; }

    [JsonPropertyName("lastVerifiedAt")]
    public DateTimeOffset? LastVerifiedAt { get; init; }
}
