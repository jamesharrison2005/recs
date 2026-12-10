using System.Text.RegularExpressions;
using Recs.Domain.ValueObjects;

namespace Recs.Seeder.Iom.Collectors;

/// <summary>
/// Filters out ended events, enriches missing event coordinates from known Isle of Man
/// venues and grounds, and merges cross-source duplicate listings.
/// </summary>
public static partial class EventDeduplicatorAndEnricher
{
    public static IReadOnlyList<IomCatalogItem> Process(
        IEnumerable<IomCatalogItem> rawEvents,
        IReadOnlyDictionary<string, GeoLocation>? knownVenues = null,
        DateTimeOffset? utcNow = null)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        var merged = new Dictionary<string, IomCatalogItem>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in rawEvents)
        {
            if (string.IsNullOrWhiteSpace(raw.Name) || !raw.EventStart.HasValue)
                continue;

            // Drop events that have already finished.
            var effectiveEnd = raw.EventEnd ?? raw.EventStart.Value.AddHours(6);
            if (effectiveEnd < now)
                continue;

            var enriched = EnrichCoordinates(raw, knownVenues);
            var dedupKey = BuildDedupKey(enriched);

            if (merged.TryGetValue(dedupKey, out var existing))
            {
                merged[dedupKey] = MergeItems(existing, enriched);
            }
            else
            {
                merged[dedupKey] = enriched;
            }
        }

        return merged.Values
            .OrderBy(e => e.EventStart)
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
            IsActive = item.IsActive
        };
    }

    private static IomCatalogItem MergeItems(IomCatalogItem primary, IomCatalogItem secondary)
    {
        var mergedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (primary.Tags is not null) mergedTags.UnionWith(primary.Tags);
        if (secondary.Tags is not null) mergedTags.UnionWith(secondary.Tags);

        var hasPrimaryCoords = primary.Latitude.HasValue && primary.Longitude.HasValue;
        var hasSecondaryCoords = secondary.Latitude.HasValue && secondary.Longitude.HasValue;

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
            IsActive = primary.IsActive && secondary.IsActive
        };
    }

    private static string BuildDedupKey(IomCatalogItem item)
    {
        var titleKey = Normalize(item.Name);
        var dateKey = item.EventStart!.Value.UtcDateTime.ToString("yyyy-MM-dd");
        var placeKey = Normalize(item.Town ?? item.Venue ?? "iom");
        return $"{titleKey}|{dateKey}|{placeKey}";
    }

    private static string Normalize(string value)
    {
        var lower = value.Trim().ToLowerInvariant();
        return NonAlnumRegex().Replace(lower, " ").Trim();
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonAlnumRegex();
}
