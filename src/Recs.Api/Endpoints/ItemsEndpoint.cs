using Recs.Api.Contracts;
using Recs.Application.Common.Interfaces;
using Recs.Domain.Enums;

namespace Recs.Api.Endpoints;

public static class ItemsEndpoint
{
    public static IEndpointRouteBuilder MapItems(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/items", async (
            string? type,
            string? category,
            string? search,
            int? limit,
            int? offset,
            IItemRepository itemRepo,
            CancellationToken ct) =>
        {
            var pageLimit = limit ?? 20;
            var pageOffset = offset ?? 0;

            if (pageLimit is <= 0 or > 100)
                return Results.BadRequest(new { error = "limit must be between 1 and 100." });

            if (pageOffset < 0)
                return Results.BadRequest(new { error = "offset must be 0 or greater." });

            ItemType? parsedType = null;
            if (!string.IsNullOrWhiteSpace(type))
            {
                if (!Enum.TryParse<ItemType>(type.Trim(), ignoreCase: true, out var value))
                    return Results.BadRequest(new { error = $"Invalid item type '{type}'. Valid values: {string.Join(", ", Enum.GetNames<ItemType>())}." });
                parsedType = value;
            }

            var items = await itemRepo.GetAllAsync(activeOnly: true, ct);
            IEnumerable<Domain.Entities.Item> query = items;

            if (parsedType.HasValue)
                query = query.Where(i => i.Type == parsedType.Value);

            if (!string.IsNullOrWhiteSpace(category))
            {
                var trimmedCategory = category.Trim();
                query = query.Where(i => i.Category.Equals(trimmedCategory, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                query = query.Where(i =>
                    i.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    i.Category.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    i.Tags.Any(t => t.Contains(term, StringComparison.OrdinalIgnoreCase)));
            }

            var ordered = query
                .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var page = ordered
                .Skip(pageOffset)
                .Take(pageLimit)
                .Select(ItemResponse.FromDomain)
                .ToList();

            return Results.Ok(new ItemsPageResponse(ordered.Count, pageLimit, pageOffset, page));
        })
        .WithName("GetItems");

        routes.MapGet("/items/{id}", async (
            string id,
            IItemRepository itemRepo,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(id))
                return Results.BadRequest(new { error = "id is required." });

            var item = await itemRepo.GetByIdAsync(id.Trim(), ct);
            if (item is null)
                return Results.NotFound(new { error = $"Item '{id}' was not found." });

            return Results.Ok(ItemResponse.FromDomain(item));
        })
        .WithName("GetItemById");

        return routes;
    }
}
