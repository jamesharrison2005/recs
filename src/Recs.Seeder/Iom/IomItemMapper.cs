using System.Globalization;
using System.Text.RegularExpressions;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;

namespace Recs.Seeder.Iom;

public readonly record struct IomItemMapResult(Item? Item, string ItemId, string? SkipReason)
{
    public static IomItemMapResult Success(Item item) => new(item, item.Id, null);
    public static IomItemMapResult Skipped(string itemId, string reason) => new(null, itemId, reason);
}

public static partial class IomItemMapper
{
    private const int NameMaxLength = 256;
    private const int CategoryMaxLength = 128;
    private const int DescriptionMaxLength = 4000;

    public static string ToSourcePrefix(string source)
    {
        var cleanSource = Slugify(string.IsNullOrWhiteSpace(source) ? "iom" : source);
        return $"iom-{cleanSource}-";
    }

    public static string ToItemId(string source, string externalId)
    {
        var cleanExternal = Slugify(externalId);
        var raw = $"{ToSourcePrefix(source)}{cleanExternal}";
        return raw.Length <= 128 ? raw : raw[..128];
    }

    public static IomItemMapResult Map(string source, IomCatalogItem raw)
    {
        if (raw is null || string.IsNullOrWhiteSpace(raw.ExternalId) || string.IsNullOrWhiteSpace(raw.Name))
            return IomItemMapResult.Skipped(string.Empty, "MissingExternalIdOrName");

        var itemId = ToItemId(source, raw.ExternalId);

        if (!Enum.TryParse<ItemType>(raw.Type?.Trim(), ignoreCase: true, out var itemType))
            return IomItemMapResult.Skipped(itemId, $"UnsupportedItemType:{raw.Type}");

        if (!TryResolveLocation(raw, out var location, out var geoError))
            return IomItemMapResult.Skipped(itemId, geoError!);

        var defaultCategory = itemType switch
        {
            ItemType.Event => "Event",
            ItemType.Activity => "Activity",
            _ => "Restaurant"
        };

        var category = Truncate(
            string.IsNullOrWhiteSpace(raw.Category) ? defaultCategory : raw.Category.Trim(),
            CategoryMaxLength);

        var priceTier = ParsePriceTier(raw.PriceTier);

        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (raw.Tags is not null)
        {
            foreach (var tag in raw.Tags.Where(t => !string.IsNullOrWhiteSpace(t)))
                tags.Add(tag.Trim().ToLowerInvariant());
        }

        var effectiveTown = !string.IsNullOrWhiteSpace(raw.Town)
            ? raw.Town.Trim()
            : IomGeoLookup.FindNearestTown(location.Latitude, location.Longitude);

        tags.Add(effectiveTown.ToLowerInvariant());

        if (!string.IsNullOrWhiteSpace(raw.Venue))
            tags.Add(raw.Venue.Trim().ToLowerInvariant());

        var description = BuildDescription(raw, effectiveTown);
        var (verificationStatus, confidenceScore) = ResolveVerification(source, raw);
        var sourceName = Truncate(
            !string.IsNullOrWhiteSpace(raw.SourceName) ? raw.SourceName.Trim() : (string.IsNullOrWhiteSpace(source) ? "iom" : source.Trim()),
            128);
        var lastVerifiedAt = raw.LastVerifiedAt;

        if (itemType == ItemType.Event)
        {
            if (!raw.EventStart.HasValue)
                return IomItemMapResult.Skipped(itemId, "MissingEventStart");

            if (raw.EventEnd.HasValue && raw.EventEnd.Value < raw.EventStart.Value)
                return IomItemMapResult.Skipped(itemId, "EventEndBeforeStart");

            var eventItem = Item.CreateEvent(
                id: itemId,
                name: Truncate(raw.Name.Trim(), NameMaxLength),
                category: category,
                priceTier: priceTier,
                location: location,
                eventStart: raw.EventStart.Value,
                eventEnd: raw.EventEnd,
                tags: tags,
                description: description,
                isActive: raw.IsActive,
                verificationStatus: verificationStatus,
                confidenceScore: confidenceScore,
                sourceName: sourceName,
                lastVerifiedAt: lastVerifiedAt);

            return IomItemMapResult.Success(eventItem);
        }

        if (itemType == ItemType.Activity)
        {
            var activityItem = Item.CreateActivity(
                id: itemId,
                name: Truncate(raw.Name.Trim(), NameMaxLength),
                category: category,
                priceTier: priceTier,
                location: location,
                tags: tags,
                description: description,
                isActive: raw.IsActive,
                verificationStatus: verificationStatus,
                confidenceScore: confidenceScore,
                sourceName: sourceName,
                lastVerifiedAt: lastVerifiedAt);

            return IomItemMapResult.Success(activityItem);
        }

        var venueItem = Item.CreateRestaurant(
            id: itemId,
            name: Truncate(raw.Name.Trim(), NameMaxLength),
            category: category,
            priceTier: priceTier,
            location: location,
            tags: tags,
            description: description,
            isActive: raw.IsActive,
            verificationStatus: verificationStatus,
            confidenceScore: confidenceScore,
            sourceName: sourceName,
            lastVerifiedAt: lastVerifiedAt);

        return IomItemMapResult.Success(venueItem);
    }

    private static (VerificationStatus Status, float Confidence) ResolveVerification(string source, IomCatalogItem raw)
    {
        if (!string.IsNullOrWhiteSpace(raw.VerificationStatus) &&
            Enum.TryParse<VerificationStatus>(raw.VerificationStatus.Trim(), ignoreCase: true, out var parsed))
        {
            var conf = raw.ConfidenceScore ?? Collectors.IomEventSource.DefaultConfidenceFor(parsed);
            return (parsed, Math.Clamp(conf, 0f, 1f));
        }

        var cleanSource = (source ?? string.Empty).Trim().ToLowerInvariant();
        var defaultStatus = cleanSource switch
        {
            "iom-recurring" => VerificationStatus.ScheduledRecurring,
            "iom-curated-activities" => VerificationStatus.OfficialListing,
            "iom-curated" => VerificationStatus.OfficialListing,
            "osm-overpass" or "osm-activities" => VerificationStatus.OfficialListing,
            _ => VerificationStatus.Unverified
        };

        var defaultConfidence = raw.ConfidenceScore ?? (cleanSource is "osm-overpass" or "osm-activities"
            ? 0.75f
            : Collectors.IomEventSource.DefaultConfidenceFor(defaultStatus));

        return (defaultStatus, Math.Clamp(defaultConfidence, 0f, 1f));
    }

    public static IReadOnlyList<IomCatalogItem> ExpandRecurring(
        IomRecurringDocument document,
        DateTimeOffset fromUtc,
        int horizonDays = 30)
    {
        if (document?.Events is null || document.Events.Count == 0 || horizonDays <= 0)
            return Array.Empty<IomCatalogItem>();

        var expanded = new List<IomCatalogItem>();
        var startDate = fromUtc.UtcDateTime.Date;
        var endDate = startDate.AddDays(horizonDays);

        foreach (var template in document.Events)
        {
            if (string.IsNullOrWhiteSpace(template.ExternalId) || string.IsNullOrWhiteSpace(template.Name))
                continue;

            if (!Enum.TryParse<DayOfWeek>(template.DayOfWeek?.Trim(), ignoreCase: true, out var targetDay))
                continue;

            if (!TimeOnly.TryParseExact(template.StartTimeUtc?.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var startTime))
                continue;

            var duration = TimeSpan.FromMinutes(Math.Max(15, template.DurationMinutes));

            for (var date = startDate; date <= endDate; date = date.AddDays(1))
            {
                if (date.DayOfWeek != targetDay)
                    continue;

                var eventStart = new DateTimeOffset(date.Year, date.Month, date.Day, startTime.Hour, startTime.Minute, startTime.Second, TimeSpan.Zero);
                var eventEnd = eventStart.Add(duration);

                if (eventEnd < fromUtc)
                    continue;

                expanded.Add(new IomCatalogItem
                {
                    ExternalId = $"{template.ExternalId}-{date:yyyy-MM-dd}",
                    Name = template.Name,
                    Type = nameof(ItemType.Event),
                    Category = template.Category,
                    PriceTier = template.PriceTier,
                    Latitude = template.Latitude,
                    Longitude = template.Longitude,
                    Venue = template.Venue,
                    Town = template.Town,
                    Tags = template.Tags is null ? ["recurring", "check-organiser"] : [.. template.Tags, "recurring", "check-organiser"],
                    Description = template.Description,
                    EventStart = eventStart,
                    EventEnd = eventEnd,
                    SourceUrl = template.SourceUrl,
                    IsActive = template.IsActive,
                    VerificationStatus = nameof(VerificationStatus.ScheduledRecurring),
                    ConfidenceScore = 0.65f,
                    SourceName = document.Source,
                    LastVerifiedAt = fromUtc
                });
            }
        }

        return expanded;
    }

    private static bool TryResolveLocation(IomCatalogItem raw, out GeoLocation location, out string? error)
    {
        if (raw.Latitude.HasValue && raw.Longitude.HasValue)
        {
            var lat = raw.Latitude.Value;
            var lon = raw.Longitude.Value;
            if (double.IsNaN(lat) || double.IsInfinity(lat) || double.IsNaN(lon) || double.IsInfinity(lon) ||
                lat is < -90 or > 90 || lon is < -180 or > 180)
            {
                location = default;
                error = "InvalidCoordinates";
                return false;
            }

            if (!IomGeoLookup.IsWithinIsleOfMan(lat, lon))
            {
                location = default;
                error = "OutsideIsleOfManBounds";
                return false;
            }

            location = new GeoLocation(lat, lon);
            error = null;
            return true;
        }

        if (IomGeoLookup.TryResolve(raw.Venue, raw.Town, out location))
        {
            error = null;
            return true;
        }

        error = "MissingCoordinates";
        return false;
    }

    private static PriceTier ParsePriceTier(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return PriceTier.Free;

        return Enum.TryParse<PriceTier>(raw.Trim(), ignoreCase: true, out var tier)
            ? tier
            : PriceTier.Free;
    }

    private static string? BuildDescription(IomCatalogItem raw, string? effectiveTown = null)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(raw.Description))
            parts.Add(raw.Description.Trim());

        var town = !string.IsNullOrWhiteSpace(raw.Town) ? raw.Town.Trim() : effectiveTown;

        if (!string.IsNullOrWhiteSpace(raw.Venue) && !string.IsNullOrWhiteSpace(town))
            parts.Add($"Location: {raw.Venue.Trim()}, {town}");
        else if (!string.IsNullOrWhiteSpace(raw.Venue))
            parts.Add($"Location: {raw.Venue.Trim()}");
        else if (!string.IsNullOrWhiteSpace(town))
            parts.Add($"Town: {town}");

        if (!string.IsNullOrWhiteSpace(raw.SourceUrl))
            parts.Add($"More info: {raw.SourceUrl.Trim()}");

        if (parts.Count == 0)
            return null;

        return Truncate(string.Join(" | ", parts), DescriptionMaxLength);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static string Slugify(string value)
    {
        var lower = value.Trim().ToLowerInvariant();
        var slug = NonAlphaNumericRegex().Replace(lower, "-").Trim('-');
        return string.IsNullOrEmpty(slug) ? "item" : slug;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonAlphaNumericRegex();
}
