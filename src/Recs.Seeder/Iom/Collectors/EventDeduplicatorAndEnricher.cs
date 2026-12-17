using System.Text.RegularExpressions;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;

namespace Recs.Seeder.Iom.Collectors;

/// <summary>
/// Runs the quality classifier (dropping cancelled/TBC/phantom events and reclassifying
/// long-running promotional tours/exhibitions to Activity), enriches missing Isle of Man
/// coordinates, and merges cross-source duplicate listings preferring higher-trust sources.
/// </summary>
public static partial class EventDeduplicatorAndEnricher
{
    public static IReadOnlyList<IomCatalogItem> Process(
        IEnumerable<IomCatalogItem> rawEvents,
        IReadOnlyDictionary<string, GeoLocation>? knownVenues = null,
        DateTimeOffset? utcNow = null)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        var merged = new List<IomCatalogItem>();

        foreach (var raw in rawEvents)
        {
            var decision = EventQualityClassifier.Evaluate(raw, now);
            if (decision.Action == EventQualityAction.Drop || decision.Item is null)
                continue;

            var candidate = EnrichCoordinates(decision.Item, knownVenues);
            var matchIndex = FindDuplicateIndex(merged, candidate);

            if (matchIndex >= 0)
            {
                merged[matchIndex] = MergeItems(merged[matchIndex], candidate);
            }
            else
            {
                merged.Add(candidate);
            }
        }

        return merged
            .OrderBy(e => e.EventStart ?? DateTimeOffset.MaxValue)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyDictionary<string, GeoLocation> BuildVenueLookup(IEnumerable<IomCatalogItem> venues)
    {
        var map = new Dictionary<string, GeoLocation>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in venues)
        {
            if (string.IsNullOrWhiteSpace(v.Name) || !v.Latitude.HasValue || !v.Longitude.HasValue)
                continue;

            if (!IomGeoLookup.IsWithinIsleOfMan(v.Latitude.Value, v.Longitude.Value))
                continue;

            map.TryAdd(v.Name.Trim(), new GeoLocation(v.Latitude.Value, v.Longitude.Value));
        }
        return map;
    }

    private static int FindDuplicateIndex(List<IomCatalogItem> existingItems, IomCatalogItem candidate)
    {
        var candTitle = Normalize(candidate.Name);
        var candDate = candidate.EventStart?.UtcDateTime.ToString("yyyy-MM-dd");

        for (int i = 0; i < existingItems.Count; i++)
        {
            var existing = existingItems[i];
            var existTitle = Normalize(existing.Name);

            bool titlesMatch = candTitle.Equals(existTitle, StringComparison.OrdinalIgnoreCase) ||
                               (Math.Min(candTitle.Length, existTitle.Length) >= 16 &&
                                (candTitle.StartsWith(existTitle, StringComparison.OrdinalIgnoreCase) ||
                                 existTitle.StartsWith(candTitle, StringComparison.OrdinalIgnoreCase)));

            if (!titlesMatch)
                continue;

            // Both reclassified to seasonal Activities with same/prefix title -> merge cross-source duplicate.
            if (string.Equals(existing.Type, nameof(ItemType.Activity), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(candidate.Type, nameof(ItemType.Activity), StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }

            // Dated events: same start date (regardless of minor town/venue wording differences like "Manx Museum" vs "Douglas").
            var existDate = existing.EventStart?.UtcDateTime.ToString("yyyy-MM-dd");
            if (!string.IsNullOrEmpty(candDate) && candDate == existDate)
            {
                return i;
            }
        }

        return -1;
    }

    private static IomCatalogItem EnrichCoordinates(
        IomCatalogItem item,
        IReadOnlyDictionary<string, GeoLocation>? knownVenues)
    {
        if (item.Latitude.HasValue && item.Longitude.HasValue &&
            IomGeoLookup.IsWithinIsleOfMan(item.Latitude.Value, item.Longitude.Value))
        {
            return item;
        }

        GeoLocation resolved = default;
        bool found = false;

        if (knownVenues is not null && !string.IsNullOrWhiteSpace(item.Venue))
        {
            var venueName = item.Venue.Trim();
            if (knownVenues.TryGetValue(venueName, out resolved))
            {
                found = true;
            }
            else
            {
                foreach (var kvp in knownVenues)
                {
                    if (venueName.Contains(kvp.Key, StringComparison.OrdinalIgnoreCase) ||
                        kvp.Key.Contains(venueName, StringComparison.OrdinalIgnoreCase))
                    {
                        resolved = kvp.Value;
                        found = true;
                        break;
                    }
                }
            }
        }

        if (!found)
        {
            found = IomGeoLookup.TryResolve(item.Venue, item.Town, out resolved);
        }

        if (!found)
            return item;

        return new IomCatalogItem
        {
            ExternalId = item.ExternalId,
            Name = item.Name,
            Type = item.Type,
            Category = item.Category,
            PriceTier = item.PriceTier,
            Latitude = Math.Round(resolved.Latitude, 6),
            Longitude = Math.Round(resolved.Longitude, 6),
            Venue = item.Venue,
            Town = item.Town,
            Tags = item.Tags,
            Description = item.Description,
            EventStart = item.EventStart,
            EventEnd = item.EventEnd,
            SourceUrl = item.SourceUrl,
            IsActive = item.IsActive,
            VerificationStatus = item.VerificationStatus,
            ConfidenceScore = item.ConfidenceScore,
            SourceName = item.SourceName,
            LastVerifiedAt = item.LastVerifiedAt
        };
    }

    private static IomCatalogItem MergeItems(IomCatalogItem first, IomCatalogItem second)
    {
        // Prefer the higher-trust source as primary when merging cross-source duplicates.
        var firstRank = TrustRank(first.VerificationStatus, first.ConfidenceScore);
        var secondRank = TrustRank(second.VerificationStatus, second.ConfidenceScore);
        var (primary, secondary) = secondRank > firstRank ? (second, first) : (first, second);

        var mergedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (primary.Tags is not null) mergedTags.UnionWith(primary.Tags);
        if (secondary.Tags is not null) mergedTags.UnionWith(secondary.Tags);

        var hasPrimaryCoords = primary.Latitude.HasValue && primary.Longitude.HasValue;
        var lat = hasPrimaryCoords ? primary.Latitude : secondary.Latitude;
        var lon = hasPrimaryCoords ? primary.Longitude : secondary.Longitude;

        var description = (primary.Description?.Length ?? 0) >= (secondary.Description?.Length ?? 0)
            ? primary.Description
            : secondary.Description;

        var category = !string.Equals(primary.Category, "Event", StringComparison.OrdinalIgnoreCase)
            ? primary.Category
            : secondary.Category;

        return new IomCatalogItem
        {
            ExternalId = primary.ExternalId,
            Name = primary.Name,
            Type = primary.Type,
            Category = category,
            PriceTier = primary.PriceTier ?? secondary.PriceTier,
            Latitude = lat,
            Longitude = lon,
            Venue = !string.IsNullOrWhiteSpace(primary.Venue) ? primary.Venue : secondary.Venue,
            Town = !string.IsNullOrWhiteSpace(primary.Town) ? primary.Town : secondary.Town,
            Tags = mergedTags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
            Description = description,
            EventStart = primary.EventStart,
            EventEnd = primary.EventEnd ?? secondary.EventEnd,
            SourceUrl = primary.SourceUrl ?? secondary.SourceUrl,
            IsActive = primary.IsActive && secondary.IsActive,
            VerificationStatus = primary.VerificationStatus ?? secondary.VerificationStatus,
            ConfidenceScore = Math.Max(primary.ConfidenceScore ?? 0f, secondary.ConfidenceScore ?? 0f) is > 0f and var maxConf
                ? maxConf
                : null,
            SourceName = primary.SourceName ?? secondary.SourceName,
            LastVerifiedAt = primary.LastVerifiedAt ?? secondary.LastVerifiedAt
        };
    }

    private static float TrustRank(string? statusRaw, float? confidence)
    {
        if (confidence.HasValue)
            return confidence.Value;

        if (!string.IsNullOrWhiteSpace(statusRaw) &&
            Enum.TryParse<VerificationStatus>(statusRaw.Trim(), ignoreCase: true, out var status))
        {
            return IomEventSource.DefaultConfidenceFor(status);
        }

        return 0.6f;
    }

    private static string Normalize(string value)
    {
        var lower = value.Trim().ToLowerInvariant();
        return NonAlnumRegex().Replace(lower, " ").Trim();
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonAlnumRegex();
}
