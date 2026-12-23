using Recs.Api.Contracts;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;

namespace Recs.Api.Endpoints;

public static class UsersEndpoint
{
    public static IEndpointRouteBuilder MapUsers(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/users/{userId}", async (
            string userId,
            IUserRepository userRepo,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(userId))
                return Results.BadRequest(new { error = "userId is required." });

            var user = await userRepo.GetByIdAsync(userId.Trim(), ct);
            if (user is null)
                return Results.NotFound(new { error = $"User '{userId}' was not found." });

            return Results.Ok(UserProfileResponse.FromDomain(user));
        })
        .WithName("GetUserProfile");

        routes.MapPut("/users/{userId}/preferences", async (
            string userId,
            UpdateUserPreferencesRequest request,
            HttpContext httpContext,
            IUserRepository userRepo,
            IUnitOfWork unitOfWork,
            AuthOptions authOptions,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(userId))
                return Results.BadRequest(new { error = "userId is required." });

            if (request.MaxTravelDistanceKm.HasValue &&
                (double.IsNaN(request.MaxTravelDistanceKm.Value) ||
                 double.IsInfinity(request.MaxTravelDistanceKm.Value) ||
                 request.MaxTravelDistanceKm.Value <= 0))
            {
                return Results.BadRequest(new { error = "maxTravelDistanceKm must be greater than 0." });
            }

            GeoLocation? homeLocation = null;
            if (request.HomeLocation is not null)
            {
                var lat = request.HomeLocation.Latitude;
                var lon = request.HomeLocation.Longitude;
                if (double.IsNaN(lat) || double.IsInfinity(lat) || lat is < -90.0 or > 90.0)
                    return Results.BadRequest(new { error = "homeLocation.latitude must be between -90 and 90." });

                if (double.IsNaN(lon) || double.IsInfinity(lon) || lon is < -180.0 or > 180.0)
                    return Results.BadRequest(new { error = "homeLocation.longitude must be between -180 and 180." });

                homeLocation = new GeoLocation(lat, lon);
            }

            var parsedPriceTiers = new List<PriceTier>();
            if (request.PreferredPriceTiers is not null)
            {
                foreach (var rawTier in request.PreferredPriceTiers)
                {
                    if (string.IsNullOrWhiteSpace(rawTier) ||
                        !Enum.TryParse<PriceTier>(rawTier.Trim(), ignoreCase: true, out var tier))
                    {
                        return Results.BadRequest(new
                        {
                            error = $"Invalid price tier '{rawTier}'. Valid values: {string.Join(", ", Enum.GetNames<PriceTier>())}."
                        });
                    }
                    parsedPriceTiers.Add(tier);
                }
            }

            var preferences = new UserPreferences(
                preferredCategories: request.PreferredCategories,
                preferredPriceTiers: parsedPriceTiers,
                preferredTags: request.PreferredTags,
                maxTravelDistanceKm: request.MaxTravelDistanceKm);

            var trimmedUserId = userId.Trim();
            var user = await userRepo.GetByIdAsync(trimmedUserId, ct);
            if (AuthHelpers.CheckAccountMutationAccess(httpContext.User, user, trimmedUserId, authOptions) is { } denied)
                return denied;

            if (user is null)
            {
                var desiredName = string.IsNullOrWhiteSpace(request.Username)
                    ? trimmedUserId
                    : request.Username.Trim();
                var uniqueName = await ResolveUniqueUsernameAsync(userRepo, desiredName, ct);

                user = new User(trimmedUserId, uniqueName, homeLocation, preferences);
                await userRepo.AddAsync(user, ct);
                await unitOfWork.SaveChangesAsync(ct);

                return Results.Created(
                    $"/users/{Uri.EscapeDataString(trimmedUserId)}",
                    UserProfileResponse.FromDomain(user));
            }

            user.UpdatePreferences(preferences);
            user.UpdateLocation(homeLocation);
            await userRepo.UpdateAsync(user, ct);
            await unitOfWork.SaveChangesAsync(ct);

            return Results.Ok(UserProfileResponse.FromDomain(user));
        })
        .WithName("UpdateUserPreferences");

        return routes;
    }

    private static async Task<string> ResolveUniqueUsernameAsync(
        IUserRepository userRepo,
        string candidate,
        CancellationToken ct)
    {
        var baseName = candidate.Length > 100 ? candidate[..100] : candidate;
        if (await userRepo.GetByUsernameAsync(baseName, ct) is null)
            return baseName;

        return $"{baseName}-{Guid.NewGuid().ToString("N")[..8]}";
    }
}
