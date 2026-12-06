using Recs.Api.Contracts;
using Recs.Application.Common.Interfaces;
using Recs.Domain.Entities;

namespace Recs.Api.Endpoints;

public static class RatingsEndpoint
{
    public static IEndpointRouteBuilder MapRatings(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/rate", async (
            RateItemRequest request,
            IItemRepository itemRepo,
            IUserRepository userRepo,
            IRatingRepository ratingRepo,
            IUnitOfWork unitOfWork,
            IPopularityCache popularityCache,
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
