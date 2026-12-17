using System.Text.RegularExpressions;
using Recs.Domain.Enums;

namespace Recs.Seeder.Iom.Collectors;

public enum EventQualityAction
{
    KeepAsEvent,
    ReclassifyAsActivity,
    Drop
}

public readonly record struct EventQualityDecision(
    EventQualityAction Action,
    IomCatalogItem? Item,
    string? Reason);

/// <summary>
/// Filters phantom, cancelled, postponed, and placeholder events, and reclassifies
/// multi-week tourism brochure tours/exhibitions into <see cref="ItemType.Activity"/>
/// so they don't falsely appear as "happening today" in the dated Events feed.
/// </summary>
public static partial class EventQualityClassifier
{
    public const int LongRunningEventThresholdDays = 21;

    private static readonly string[] DropPhrases =
    [
        "cancelled",
        "canceled",
        "postponed",
        "event closed",
        "no longer taking place",
        "date to be confirmed",
        "dates to be confirmed",
        "expressions of interest"
    ];

    private static readonly string[] OnlineCompetitionHints =
    [
        "photography competition",
        "photo competition",
        "art competition",
        "writing competition",
        "online competition"
    ];

    private static readonly string[] SeasonSeriesHints =
    [
        "race meeting",
        "championship series",
        "league season",
        "winter league",
        "summer series"
    ];

    public static EventQualityDecision Evaluate(IomCatalogItem raw, DateTimeOffset now)
    {
        if (raw is null || string.IsNullOrWhiteSpace(raw.Name))
            return new EventQualityDecision(EventQualityAction.Drop, null, "MissingName");

        var title = raw.Name.Trim();
        var desc = raw.Description?.Trim() ?? string.Empty;
        var combined = $"{title} {desc}".ToLowerInvariant();

        // 1. Drop cancelled, postponed, or TBC placeholder listings.
        foreach (var phrase in DropPhrases)
        {
            if (combined.Contains(phrase, StringComparison.Ordinal))
                return new EventQualityDecision(EventQualityAction.Drop, null, $"CancelledOrPlaceholder:{phrase}");
        }

        if (TbcWordRegex().IsMatch(title))
            return new EventQualityDecision(EventQualityAction.Drop, null, "CancelledOrPlaceholder:tbc");

        if (!raw.EventStart.HasValue)
            return new EventQualityDecision(EventQualityAction.KeepAsEvent, raw, null);

        var effectiveEnd = raw.EventEnd ?? raw.EventStart.Value.AddHours(6);
        if (effectiveEnd < now)
            return new EventQualityDecision(EventQualityAction.Drop, null, "Ended");

        var durationDays = (effectiveEnd - raw.EventStart.Value).TotalDays;

        // 2. Drop long-running online/submission competitions (not an in-person dated event).
        if (durationDays > 30 && OnlineCompetitionHints.Any(h => combined.Contains(h, StringComparison.Ordinal)))
            return new EventQualityDecision(EventQualityAction.Drop, null, "LongRunningCompetition");

        // 3. Drop vague multi-month motorsport/league season spans (e.g. 98-day "Race Meeting")
        // where no specific race dates exist, preventing false "happening today" recommendations.
        if (durationDays > LongRunningEventThresholdDays &&
            SeasonSeriesHints.Any(h => combined.Contains(h, StringComparison.Ordinal)))
        {
            return new EventQualityDecision(EventQualityAction.Drop, null, "AmbiguousSeasonSpan");
        }

        // 4. Reclassify >21-day seasonal tours, exhibitions, and soft-play seasons into Activity.
        if (durationDays > LongRunningEventThresholdDays)
        {
            var reclassified = ReclassifyAsActivity(raw);
            return new EventQualityDecision(EventQualityAction.ReclassifyAsActivity, reclassified, "LongRunningPromoOrExhibition");
        }

        return new EventQualityDecision(EventQualityAction.KeepAsEvent, raw, null);
    }

    private static IomCatalogItem ReclassifyAsActivity(IomCatalogItem raw)
    {
        var tags = new HashSet<string>(raw.Tags ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase)
        {
            "seasonal"
        };

        var titleLower = raw.Name.ToLowerInvariant();
        var category = raw.Category;

        if (titleLower.Contains("dragon's castle") || titleLower.Contains("pop-in and play") || titleLower.Contains("soft play"))
        {
            category = "Family & Kids";
            tags.Add("family-friendly");
            tags.Add("indoor");
            tags.Remove("live-music");
        }
        else if (titleLower.Contains("tour") || titleLower.Contains("sightseeing") || titleLower.Contains("experience") || titleLower.Contains("gin line"))
        {
            category = "Attractions";
            tags.Add("tour");
            tags.Add("bookable");
        }
        else if (string.Equals(category, "Event", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(category, "Arts & Culture", StringComparison.OrdinalIgnoreCase))
        {
            category = "Heritage & Museums";
            tags.Add("exhibition");
            tags.Add("indoor");
        }

        var dateWindowNote = raw.EventStart.HasValue && raw.EventEnd.HasValue
            ? $"Seasonal schedule: {raw.EventStart.Value:d MMM yyyy} – {raw.EventEnd.Value:d MMM yyyy}."
            : null;

        var description = string.IsNullOrWhiteSpace(raw.Description)
            ? dateWindowNote
            : (dateWindowNote is not null && !raw.Description.Contains("Seasonal schedule:", StringComparison.OrdinalIgnoreCase)
                ? $"{raw.Description.Trim()} ({dateWindowNote})"
                : raw.Description.Trim());

        return new IomCatalogItem
        {
            ExternalId = raw.ExternalId,
            Name = raw.Name,
            Type = nameof(ItemType.Activity),
            Category = category,
            PriceTier = raw.PriceTier,
            Latitude = raw.Latitude,
            Longitude = raw.Longitude,
            Venue = raw.Venue,
            Town = raw.Town,
            Tags = tags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
            Description = description,
            EventStart = null,
            EventEnd = null,
            SourceUrl = raw.SourceUrl,
            IsActive = raw.IsActive,
            VerificationStatus = raw.VerificationStatus,
            ConfidenceScore = raw.ConfidenceScore,
            SourceName = raw.SourceName,
            LastVerifiedAt = raw.LastVerifiedAt
        };
    }

    [GeneratedRegex(@"\btbc\b|\btba\b", RegexOptions.IgnoreCase)]
    private static partial Regex TbcWordRegex();
}
