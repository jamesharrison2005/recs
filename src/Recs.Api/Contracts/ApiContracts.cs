using Recs.Application.Models;
using Recs.Domain.Entities;
using Recs.Domain.Enums;

namespace Recs.Api.Contracts;

public sealed record LocationResponse(double Latitude, double Longitude);

public sealed record ItemResponse(
    string Id,
    string Name,
    ItemType Type,
    string Category,
    PriceTier PriceTier,
    LocationResponse Location,
    IReadOnlyList<string> Tags,
    string? Description,
    DateTimeOffset? EventStart,
    DateTimeOffset? EventEnd,
    bool IsActive)
{
    public static ItemResponse FromDomain(Item item) => new(
        item.Id,
        item.Name,
        item.Type,
        item.Category,
        item.PriceTier,
        new LocationResponse(item.Location.Latitude, item.Location.Longitude),
        item.Tags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
        item.Description,
        item.EventStart,
        item.EventEnd,
        item.IsActive);
}

public sealed record RecommendationResponse(
    ItemResponse Item,
    float Score,
    RecommendationSource Source)
{
    public static RecommendationResponse FromResult(RecommendationResult result) => new(
        ItemResponse.FromDomain(result.Item),
        MathF.Round(result.Score, 4),
        result.Source);
}

public sealed record ItemsPageResponse(
    int Total,
    int Limit,
    int Offset,
    IReadOnlyList<ItemResponse> Items);

public sealed record RateItemRequest(
    string UserId,
    string ItemId,
    float Score,
    string? Review = null);

public sealed record RateItemResponse(
    string Id,
    string UserId,
    string ItemId,
    float Score,
    string? Review,
    DateTimeOffset Timestamp,
    bool Updated);
