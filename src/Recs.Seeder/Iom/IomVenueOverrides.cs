using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Recs.Domain.Entities;
using Recs.Domain.Enums;

namespace Recs.Seeder.Iom;

public sealed class IomVenueOverridesDocument
{
    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("overrides")]
    public List<IomVenueOverride> Overrides { get; init; } = new();
}

public sealed class IomVenueOverride
{
    /// <summary>
    /// Exact Item.Id (e.g. "iom-osm-overpass-way-419950956") or OSM externalId
    /// (e.g. "way-419950956"). Optional if Name is provided.
    /// </summary>
    [JsonPropertyName("itemId")]
    public string? ItemId { get; init; }

    /// <summary>
    /// Case-insensitive venue name fallback so closures survive OSM node/way ID changes.
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>
    /// Optional Isle of Man town qualifier when matching by Name (e.g. "Douglas").
    /// </summary>
    [JsonPropertyName("town")]
    public string? Town { get; init; }

    [JsonPropertyName("isActive")]
    public bool? IsActive { get; init; }

    [JsonPropertyName("reason")]
    public string? Reason { get; init; }

    [JsonPropertyName("verifiedAt")]
    public string? VerifiedAt { get; init; }

    [JsonPropertyName("renameTo")]
    public string? RenameTo { get; init; }

    [JsonPropertyName("category")]
    public string? Category { get; init; }

    [JsonPropertyName("priceTier")]
    public string? PriceTier { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("sourceUrl")]
    public string? SourceUrl { get; init; }

    [JsonPropertyName("clearSourceUrl")]
    public bool ClearSourceUrl { get; init; }

    [JsonPropertyName("addTags")]
    public List<string>? AddTags { get; init; }

    [JsonPropertyName("removeTags")]
    public List<string>? RemoveTags { get; init; }
}

public readonly record struct OverrideApplyResult(int MatchedItems, int DeactivatedItems);

public static partial class IomVenueOverrideApplier
{
    public static OverrideApplyResult Apply(
        IomVenueOverridesDocument? document,
        IDictionary<string, Item> itemsById)
    {
        if (document?.Overrides is null || document.Overrides.Count == 0 || itemsById.Count == 0)
            return new OverrideApplyResult(0, 0);

        int matchedCount = 0;
        int deactivatedCount = 0;

        foreach (var rule in document.Overrides)
        {
            var targets = FindMatchingItems(rule, itemsById);
            foreach (var item in targets)
            {
                var wasActive = item.IsActive;
                ApplyRuleToItem(rule, item);
                matchedCount++;

                if (wasActive && !item.IsActive)
                    deactivatedCount++;
            }
        }

        return new OverrideApplyResult(matchedCount, deactivatedCount);
    }

    private static List<Item> FindMatchingItems(IomVenueOverride rule, IDictionary<string, Item> itemsById)
    {
        var matches = new List<Item>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(rule.ItemId))
        {
            var id = rule.ItemId.Trim();
            if (itemsById.TryGetValue(id, out var exact) && seen.Add(exact.Id))
            {
                matches.Add(exact);
            }
            else
            {
                // Also support matching by OSM externalId suffix (e.g. "way-419950956").
                var suffix = "-" + id;
                foreach (var item in itemsById.Values)
                {
                    if (item.Id.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && seen.Add(item.Id))
                        matches.Add(item);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(rule.Name))
        {
            var targetName = rule.Name.Trim();
            var targetTown = rule.Town?.Trim();

            foreach (var item in itemsById.Values)
            {
                if (!item.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!string.IsNullOrWhiteSpace(targetTown) && !MatchesTown(item, targetTown))
                    continue;

                if (seen.Add(item.Id))
                    matches.Add(item);
            }
        }

        return matches;
    }

    private static bool MatchesTown(Item item, string town)
    {
        if (item.Tags.Contains(town))
            return true;

        if (!string.IsNullOrWhiteSpace(item.Description) &&
            item.Description.Contains(town, StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static void ApplyRuleToItem(IomVenueOverride rule, Item item)
    {
        var hasMetadataChanges =
            !string.IsNullOrWhiteSpace(rule.RenameTo) ||
            !string.IsNullOrWhiteSpace(rule.Category) ||
            !string.IsNullOrWhiteSpace(rule.PriceTier) ||
            !string.IsNullOrWhiteSpace(rule.Description) ||
            !string.IsNullOrWhiteSpace(rule.SourceUrl) ||
            rule.ClearSourceUrl ||
            (rule.AddTags is { Count: > 0 }) ||
            (rule.RemoveTags is { Count: > 0 });

        var effectiveActive = rule.IsActive ?? item.IsActive;

        if (!hasMetadataChanges)
        {
            if (rule.IsActive.HasValue)
                item.UpdateStatus(rule.IsActive.Value);
            return;
        }

        var tags = new HashSet<string>(item.Tags, StringComparer.OrdinalIgnoreCase);
        if (rule.RemoveTags is not null)
        {
            foreach (var tag in rule.RemoveTags.Where(t => !string.IsNullOrWhiteSpace(t)))
                tags.Remove(tag.Trim());
        }

        if (rule.AddTags is not null)
        {
            foreach (var tag in rule.AddTags.Where(t => !string.IsNullOrWhiteSpace(t)))
                tags.Add(tag.Trim().ToLowerInvariant());
        }

        var priceTier = item.PriceTier;
        if (!string.IsNullOrWhiteSpace(rule.PriceTier) &&
            Enum.TryParse<PriceTier>(rule.PriceTier.Trim(), ignoreCase: true, out var parsedTier))
        {
            priceTier = parsedTier;
        }

        var effectiveDescription = !string.IsNullOrWhiteSpace(rule.Description)
            ? rule.Description.Trim()
            : item.Description;

        if (rule.ClearSourceUrl || !string.IsNullOrWhiteSpace(rule.SourceUrl))
        {
            effectiveDescription = RewriteMoreInfoUrl(effectiveDescription, rule.SourceUrl, rule.ClearSourceUrl);
        }

        item.UpdateDetails(
            name: !string.IsNullOrWhiteSpace(rule.RenameTo) ? rule.RenameTo.Trim() : item.Name,
            category: !string.IsNullOrWhiteSpace(rule.Category) ? rule.Category.Trim() : item.Category,
            priceTier: priceTier,
            location: item.Location,
            tags: tags,
            description: effectiveDescription,
            eventStart: item.EventStart,
            eventEnd: item.EventEnd,
            isActive: effectiveActive);
    }

    internal static string? RewriteMoreInfoUrl(string? description, string? replacementUrl, bool clearUrl)
    {
        var stripped = string.IsNullOrWhiteSpace(description)
            ? string.Empty
            : MoreInfoLinkRegex().Replace(description, string.Empty).Trim().TrimEnd('|').Trim();

        if (clearUrl && string.IsNullOrWhiteSpace(replacementUrl))
            return string.IsNullOrWhiteSpace(stripped) ? null : stripped;

        if (!string.IsNullOrWhiteSpace(replacementUrl))
        {
            var cleanUrl = replacementUrl.Trim();
            return string.IsNullOrWhiteSpace(stripped)
                ? $"More info: {cleanUrl}"
                : $"{stripped} | More info: {cleanUrl}";
        }

        return string.IsNullOrWhiteSpace(stripped) ? null : stripped;
    }

    [GeneratedRegex(@"(?:\|\s*)?More info:\s*\S+", RegexOptions.IgnoreCase)]
    private static partial Regex MoreInfoLinkRegex();
}
