using System.Text.RegularExpressions;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;

namespace Recs.Application.Services;

/// <summary>
/// Multi-token, field-weighted relevance search across items (name, category, tags,
/// description, source name, and user-facing type aliases such as "venue"/"venues").
/// </summary>
public static partial class ItemSearchEngine
{
    public sealed record SearchMatch(Item Item, double Score);

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex TokenRegex();

    public static IReadOnlyList<string> Tokenize(string? rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
            return Array.Empty<string>();

        return TokenRegex()
            .Matches(rawQuery.Trim().ToLowerInvariant())
            .Select(m => m.Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public static IReadOnlyList<SearchMatch> Search(
        IEnumerable<Item> items,
        string rawQuery,
        DateTimeOffset now,
        GeoLocation? origin = null)
    {
        var trimmed = rawQuery?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
            return Array.Empty<SearchMatch>();

        var phrase = trimmed.ToLowerInvariant();
        var tokens = Tokenize(phrase);
        if (tokens.Count == 0)
            return Array.Empty<SearchMatch>();

        var matches = new List<SearchMatch>();

        foreach (var item in items)
        {
            var score = ScoreItem(item, phrase, tokens, now, origin);
            if (score.HasValue)
            {
                matches.Add(new SearchMatch(item, score.Value));
            }
        }

        return matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Item.Type == ItemType.Event ? (m.Item.EventStart ?? DateTimeOffset.MaxValue) : DateTimeOffset.MaxValue)
            .ThenBy(m => m.Item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Item.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static double? ScoreItem(
        Item item,
        string phrase,
        IReadOnlyList<string> tokens,
        DateTimeOffset now,
        GeoLocation? origin)
    {
        var nameLower = item.Name.ToLowerInvariant();
        var nameWords = TokenRegex().Matches(nameLower).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var categoryLower = item.Category.ToLowerInvariant();
        var categoryWords = TokenRegex().Matches(categoryLower).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var descLower = item.Description?.ToLowerInvariant() ?? string.Empty;
        var descWords = string.IsNullOrEmpty(descLower)
            ? []
            : TokenRegex().Matches(descLower).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var sourceLower = item.SourceName?.ToLowerInvariant() ?? string.Empty;
        var sourceWords = string.IsNullOrEmpty(sourceLower)
            ? []
            : TokenRegex().Matches(sourceLower).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var tagsLower = item.Tags.Select(t => t.ToLowerInvariant()).ToList();

        double score = 0;

        foreach (var token in tokens)
        {
            var variants = ExpandTokenVariants(token);
            var allowSubstring = token.Length >= 3;
            double tokenBest = 0;

            foreach (var v in variants)
            {
                if (nameWords.Contains(v))
                {
                    tokenBest = Math.Max(tokenBest, 42);
                }
                else if (allowSubstring && nameLower.Contains(v, StringComparison.Ordinal))
                {
                    tokenBest = Math.Max(tokenBest, 26);
                }

                if (tagsLower.Any(t => t == v) || categoryWords.Contains(v))
                {
                    tokenBest = Math.Max(tokenBest, 36);
                }
                else if (allowSubstring &&
                         (tagsLower.Any(t => t.Contains(v, StringComparison.Ordinal)) ||
                          categoryLower.Contains(v, StringComparison.Ordinal)))
                {
                    tokenBest = Math.Max(tokenBest, 22);
                }

                if (MatchesItemType(item.Type, v))
                {
                    tokenBest = Math.Max(tokenBest, 18);
                }

                if (descWords.Contains(v) || (allowSubstring && descLower.Contains(v, StringComparison.Ordinal)))
                {
                    tokenBest = Math.Max(tokenBest, 14);
                }

                if (sourceWords.Contains(v) || (allowSubstring && sourceLower.Contains(v, StringComparison.Ordinal)))
                {
                    tokenBest = Math.Max(tokenBest, 12);
                }
            }

            // Every token in the query must match somewhere on the item
            if (tokenBest <= 0)
                return null;

            score += tokenBest;
        }

        // Phrase bonuses on item name
        if (nameLower == phrase)
            score += 120;
        else if (nameLower.StartsWith(phrase, StringComparison.Ordinal))
            score += 80;
        else if (nameLower.Contains(phrase, StringComparison.Ordinal))
            score += 55;

        // Upcoming events rise above generic items; expired past events sink below active items
        if (item.Type == ItemType.Event)
        {
            var isUpcoming = (item.EventEnd.HasValue && item.EventEnd.Value >= now) ||
                             (!item.EventEnd.HasValue && (!item.EventStart.HasValue || item.EventStart.Value >= now));

            score += isUpcoming ? 16 : -120;
        }

        // Mild trust/confidence tie-break
        score += Math.Clamp(item.ConfidenceScore, 0f, 1f) * 6.0;

        // Mild proximity tie-break when caller supplies location
        if (origin.HasValue)
        {
            var distKm = item.DistanceToKm(origin.Value);
            score -= Math.Min(12.0, distKm * 0.2);
        }

        return score;
    }

    private static IReadOnlyList<string> ExpandTokenVariants(string token)
    {
        if (token.Length <= 3)
            return [token];

        var list = new List<string> { token };
        if (token.EndsWith("ies", StringComparison.Ordinal) && token.Length > 4)
        {
            list.Add(token[..^3] + "y");
        }
        else if (token.EndsWith('s') && !token.EndsWith("ss", StringComparison.Ordinal))
        {
            list.Add(token[..^1]);
        }

        return list;
    }

    private static bool MatchesItemType(ItemType type, string token) => type switch
    {
        ItemType.Event => token is "event" or "events" or "fixture" or "fixtures" or "match" or "matches",
        ItemType.Activity => token is "activity" or "activities" or "club" or "clubs",
        ItemType.Restaurant => token is "venue" or "venues" or "restaurant" or "restaurants" or "place" or "places",
        _ => false
    };
}
