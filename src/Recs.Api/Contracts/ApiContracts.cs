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
    bool IsActive,
    VerificationStatus VerificationStatus,
    float ConfidenceScore,
    string? SourceName,
    DateTimeOffset? LastVerifiedAt)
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
        item.IsActive,
        item.VerificationStatus,
        MathF.Round(item.ConfidenceScore, 3),
        item.SourceName,
        item.LastVerifiedAt);
}

public sealed record RecommendationResponse(
    ItemResponse Item,
    float Score,
    RecommendationSource Source,
    double? DistanceKm,
    int? EstimatedTravelMinutes,
    TravelMode? TravelMode,
    IReadOnlyList<string> Reasons)
{
    public static RecommendationResponse FromResult(RecommendationResult result) => new(
        ItemResponse.FromDomain(result.Item),
        MathF.Round(result.Score, 4),
        result.Source,
        result.DistanceKm,
        result.EstimatedTravelMinutes,
        result.TravelMode,
        result.Reasons);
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

public sealed record UserRatingItemResponse(
    string RatingId,
    float Score,
    string? Review,
    DateTimeOffset Timestamp,
    ItemResponse Item);

public sealed record LocationRequest(double Latitude, double Longitude);

public sealed record UpdateUserPreferencesRequest(
    string? Username = null,
    LocationRequest? HomeLocation = null,
    IReadOnlyList<string>? PreferredCategories = null,
    IReadOnlyList<string>? PreferredTags = null,
    IReadOnlyList<string>? PreferredPriceTiers = null,
    double? MaxTravelDistanceKm = null);

public sealed record UserPreferencesResponse(
    IReadOnlyList<string> PreferredCategories,
    IReadOnlyList<string> PreferredTags,
    IReadOnlyList<PriceTier> PreferredPriceTiers,
    double? MaxTravelDistanceKm);

public sealed record UserProfileResponse(
    string Id,
    string Username,
    UserRole Role,
    LocationResponse? HomeLocation,
    UserPreferencesResponse Preferences,
    DateTimeOffset CreatedAt)
{
    public static UserProfileResponse FromDomain(User user) => new(
        user.Id,
        user.Username,
        user.Role,
        user.HomeLocation.HasValue
            ? new LocationResponse(user.HomeLocation.Value.Latitude, user.HomeLocation.Value.Longitude)
            : null,
        new UserPreferencesResponse(
            user.Preferences.PreferredCategories.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList(),
            user.Preferences.PreferredTags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
            user.Preferences.PreferredPriceTiers.OrderBy(p => p).ToList(),
            user.Preferences.MaxTravelDistanceKm),
        user.CreatedAt);
}

public sealed record RegisterRequest(
    string Username,
    string Email,
    string Password,
    string? OrganiserCode = null,
    LocationRequest? HomeLocation = null);

public sealed record LoginRequest(
    string Identifier,
    string Password);

public sealed record ChangePasswordRequest(
    string CurrentPassword,
    string NewPassword);

public sealed record UpdateUserRoleRequest(string Role);

public sealed record AuthUserResponse(
    string Id,
    string Username,
    string? Email,
    UserRole Role,
    LocationResponse? HomeLocation,
    UserPreferencesResponse Preferences,
    DateTimeOffset CreatedAt)
{
    public static AuthUserResponse FromDomain(User user) => new(
        user.Id,
        user.Username,
        user.Email,
        user.Role,
        user.HomeLocation.HasValue
            ? new LocationResponse(user.HomeLocation.Value.Latitude, user.HomeLocation.Value.Longitude)
            : null,
        new UserPreferencesResponse(
            user.Preferences.PreferredCategories.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList(),
            user.Preferences.PreferredTags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
            user.Preferences.PreferredPriceTiers.OrderBy(p => p).ToList(),
            user.Preferences.MaxTravelDistanceKm),
        user.CreatedAt);
}

public sealed record SubmitEventRequest(
    string Name,
    string Category,
    string? PriceTier,
    LocationRequest Location,
    DateTimeOffset EventStart,
    DateTimeOffset? EventEnd = null,
    IReadOnlyList<string>? Tags = null,
    string? Description = null,
    bool IsActive = true);

public sealed record UpdateItemStatusRequest(
    bool IsActive,
    string? Reason = null);

public sealed record SubmitItemReportRequest(
    string ReportType,
    string? UserId = null,
    string? Comment = null);

public sealed record SubmitItemReportResponse(
    string ReportId,
    ItemResponse Item,
    bool AutoDeactivated,
    int NegativeReportCount);

public sealed record ImportIcalRequest(
    string IcsContent,
    string? Category = null,
    string? PriceTier = null,
    LocationRequest? DefaultLocation = null,
    IReadOnlyList<string>? Tags = null);

public sealed record ImportIcalResponse(
    int ImportedCount,
    int SkippedCancelledCount,
    IReadOnlyList<ItemResponse> Events);
