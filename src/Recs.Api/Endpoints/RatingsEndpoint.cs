using Recs.Api.Contracts;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Domain.Entities;

namespace Recs.Api.Endpoints;

public static class RatingsEndpoint
{
    public static IEndpointRouteBuilder MapRatings(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/rate", async (
            RateItemRequest request,
            HttpContext httpContext,
            IItemRepository itemRepo,
            IUserRepository userRepo,
            IRatingRepository ratingRepo,
            IUnitOfWork unitOfWork,
            IPopularityCache popularityCache,
            AuthOptions authOptions,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.UserId))
                return Results.BadRequest(new { error = "userId is required." });

            if (string.IsNullOrWhiteSpace(request.ItemId))
                return Results.BadRequest(new { error = "itemId is required." });

            if (float.IsNaN(request.Score) || float.IsInfinity(request.Score) ||
                request.Score is < Rating.MinScore or > Rating.MaxScore)
            {
                return Results.BadRequest(new
                {
                    error = $"score must be between {Rating.MinScore} and {Rating.MaxScore}."
                });
            }

            var userId = request.UserId.Trim();
            var itemId = request.ItemId.Trim();

            var item = await itemRepo.GetByIdAsync(itemId, ct);
            if (item is null)
                return Results.NotFound(new { error = $"Item '{itemId}' was not found." });

            var user = await userRepo.GetByIdAsync(userId, ct);
            if (AuthHelpers.CheckAccountMutationAccess(httpContext.User, user, userId, authOptions) is { } denied)
                return denied;

            if (user is null)
            {
                var username = await ResolveUniqueUsernameAsync(userRepo, userId, ct);
                user = new User(userId, username);
                await userRepo.AddAsync(user, ct);
            }

            var existing = await ratingRepo.GetByUserAndItemAsync(userId, itemId, ct);
            if (existing is not null)
            {
                existing.Update(request.Score, request.Review);
                await ratingRepo.UpdateAsync(existing, ct);
                await unitOfWork.SaveChangesAsync(ct);
                popularityCache.Invalidate();

                return Results.Ok(new RateItemResponse(
                    existing.Id,
                    existing.UserId,
                    existing.ItemId,
                    existing.Score,
                    existing.Review,
                    existing.Timestamp,
                    Updated: true));
            }

            var rating = new Rating(
                id: Guid.NewGuid().ToString("N"),
                userId: userId,
                itemId: itemId,
                score: request.Score,
                review: request.Review);

            await ratingRepo.AddAsync(rating, ct);
            await unitOfWork.SaveChangesAsync(ct);
            popularityCache.Invalidate();

            return Results.Created($"/items/{Uri.EscapeDataString(itemId)}", new RateItemResponse(
                rating.Id,
                rating.UserId,
                rating.ItemId,
                rating.Score,
                rating.Review,
                rating.Timestamp,
                Updated: false));
        })
        .WithName("RateItem");

        routes.MapGet("/users/{userId}/ratings", async (
            string userId,
            IRatingRepository ratingRepo,
            IItemRepository itemRepo,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(userId))
                return Results.BadRequest(new { error = "userId is required." });

            var ratings = await ratingRepo.GetByUserIdAsync(userId.Trim(), ct);
            if (ratings.Count == 0)
                return Results.Ok(Array.Empty<UserRatingItemResponse>());

            var items = await itemRepo.GetByIdsAsync(ratings.Select(r => r.ItemId).Distinct(StringComparer.OrdinalIgnoreCase), ct);
            var itemById = items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

            var response = ratings
                .OrderByDescending(r => r.Timestamp)
                .Where(r => itemById.ContainsKey(r.ItemId))
                .Select(r => new UserRatingItemResponse(
                    r.Id,
                    r.Score,
                    r.Review,
                    r.Timestamp,
                    ItemResponse.FromDomain(itemById[r.ItemId])))
                .ToList();

            return Results.Ok(response);
        })
        .WithName("GetUserRatings");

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
