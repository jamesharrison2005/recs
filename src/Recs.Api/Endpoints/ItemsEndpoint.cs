using Recs.Api.Contracts;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Application.Services;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;

namespace Recs.Api.Endpoints;

public static class ItemsEndpoint
{
    public static IEndpointRouteBuilder MapItems(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/items", async (
            string? type,
            string? category,
            string? search,
            bool? upcomingOnly,
            bool? includePastEvents,
            bool? verifiedOnly,
            double? lat,
            double? lon,
            double? maxDistanceKm,
            int? limit,
            int? offset,
            IItemRepository itemRepo,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            var pageLimit = limit ?? 20;
            var pageOffset = offset ?? 0;

            if (pageLimit is <= 0 or > 100)
                return Results.BadRequest(new { error = "limit must be between 1 and 100." });

            if (pageOffset < 0)
                return Results.BadRequest(new { error = "offset must be 0 or greater." });

            if (lat.HasValue != lon.HasValue)
                return Results.BadRequest(new { error = "lat and lon must both be provided together." });

            if (lat.HasValue && (double.IsNaN(lat.Value) || double.IsInfinity(lat.Value) || lat.Value is < -90.0 or > 90.0))
                return Results.BadRequest(new { error = "lat must be between -90 and 90." });

            if (lon.HasValue && (double.IsNaN(lon.Value) || double.IsInfinity(lon.Value) || lon.Value is < -180.0 or > 180.0))
                return Results.BadRequest(new { error = "lon must be between -180 and 180." });

            if (maxDistanceKm.HasValue && (double.IsNaN(maxDistanceKm.Value) || double.IsInfinity(maxDistanceKm.Value) || maxDistanceKm.Value <= 0))
                return Results.BadRequest(new { error = "maxDistanceKm must be greater than 0." });

            ItemType? parsedType = null;
            if (!string.IsNullOrWhiteSpace(type))
            {
                if (!Enum.TryParse<ItemType>(type.Trim(), ignoreCase: true, out var value))
                    return Results.BadRequest(new { error = $"Invalid item type '{type}'. Valid values: {string.Join(", ", Enum.GetNames<ItemType>())}." });
                parsedType = value;
            }

            GeoLocation? origin = lat.HasValue && lon.HasValue
                ? new GeoLocation(lat.Value, lon.Value)
                : null;

            var items = await itemRepo.GetAllAsync(activeOnly: true, ct);
            IEnumerable<Domain.Entities.Item> query = items;

            if (parsedType.HasValue)
                query = query.Where(i => i.Type == parsedType.Value);

            if (verifiedOnly == true)
                query = query.Where(PredictionService.IsVerifiedEnough);

            var now = timeProvider.GetUtcNow();

            if (upcomingOnly == true)
            {
                query = query.Where(i => i.Type == ItemType.Event &&
                    ((i.EventEnd.HasValue && i.EventEnd.Value >= now) ||
                     (!i.EventEnd.HasValue && (!i.EventStart.HasValue || i.EventStart.Value >= now))));
            }
            else if (includePastEvents == false)
            {
                query = query.Where(i => i.Type != ItemType.Event ||
                    (i.EventEnd.HasValue && i.EventEnd.Value >= now) ||
                    (!i.EventEnd.HasValue && (!i.EventStart.HasValue || i.EventStart.Value >= now)));
            }

            if (!string.IsNullOrWhiteSpace(category))
            {
                var trimmedCategory = category.Trim();
                query = query.Where(i => i.Category.Equals(trimmedCategory, StringComparison.OrdinalIgnoreCase));
            }

            if (origin.HasValue && maxDistanceKm.HasValue)
            {
                query = query.Where(i => i.DistanceToKm(origin.Value) <= maxDistanceKm.Value);
            }

            List<Item> ordered;
            if (!string.IsNullOrWhiteSpace(search))
            {
                ordered = ItemSearchEngine
                    .Search(query, search, now, origin)
                    .Select(m => m.Item)
                    .ToList();
            }
            else
            {
                ordered = upcomingOnly == true
                    ? query.OrderBy(i => i.EventStart ?? DateTimeOffset.MaxValue)
                           .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                           .ToList()
                    : query.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                           .ThenBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
                           .ToList();
            }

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

        routes.MapPatch("/items/{id}/status", async (
            string id,
            UpdateItemStatusRequest request,
            HttpContext httpContext,
            IItemRepository itemRepo,
            IUnitOfWork unitOfWork,
            IPopularityCache popularityCache,
            AuthOptions authOptions,
            CancellationToken ct) =>
        {
            if (AuthHelpers.CheckOrganiserAccess(httpContext.User, authOptions, blockSignedInMember: true) is { } denied)
                return denied;

            if (string.IsNullOrWhiteSpace(id))
                return Results.BadRequest(new { error = "id is required." });

            var item = await itemRepo.GetByIdAsync(id.Trim(), ct);
            if (item is null)
                return Results.NotFound(new { error = $"Item '{id}' was not found." });

            item.UpdateStatus(request.IsActive);
            await itemRepo.UpdateAsync(item, ct);
            await unitOfWork.SaveChangesAsync(ct);
            popularityCache.Invalidate();

            return Results.Ok(ItemResponse.FromDomain(item));
        })
        .WithName("UpdateItemStatus");

        routes.MapPost("/items/{id}/reports", async (
            string id,
            SubmitItemReportRequest request,
            HttpContext httpContext,
            IItemRepository itemRepo,
            IItemReportRepository reportRepo,
            IUnitOfWork unitOfWork,
            IPopularityCache popularityCache,
            IConfiguration config,
            IHostEnvironment env,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(id))
                return Results.BadRequest(new { error = "id is required." });

            if (string.IsNullOrWhiteSpace(request.ReportType) ||
                !Enum.TryParse<ItemReportType>(request.ReportType.Trim(), ignoreCase: true, out var reportType))
            {
                return Results.BadRequest(new
                {
                    error = $"Invalid reportType '{request.ReportType}'. Valid values: {string.Join(", ", Enum.GetNames<ItemReportType>())}."
                });
            }

            var item = await itemRepo.GetByIdAsync(id.Trim(), ct);
            if (item is null)
                return Results.NotFound(new { error = $"Item '{id}' was not found." });

            var now = timeProvider.GetUtcNow();
            var reporterId = AuthHelpers.GetAuthenticatedUserId(httpContext.User) ?? request.UserId;
            var report = new ItemReport(
                id: Guid.NewGuid().ToString("N"),
                itemId: item.Id,
                reportType: reportType,
                userId: reporterId,
                comment: request.Comment,
                createdAt: now);

            await reportRepo.AddAsync(report, ct);
            await unitOfWork.SaveChangesAsync(ct);

            bool autoDeactivated = false;
            int negativeCount = 0;

            if (reportType == ItemReportType.ConfirmedHappening)
            {
                var bumped = Math.Min(1.0f, item.ConfidenceScore + 0.15f);
                var promotedStatus = item.VerificationStatus is VerificationStatus.Unverified
                    or VerificationStatus.ScheduledRecurring
                    or VerificationStatus.FlaggedIssue
                    ? VerificationStatus.VerifiedOrganiser
                    : item.VerificationStatus;

                item.UpdateVerification(promotedStatus, bumped, item.SourceName, now);
                if (!item.IsActive)
                    item.UpdateStatus(true);
            }
            else if (reportType is ItemReportType.NotHappening or ItemReportType.PermanentlyClosed)
            {
                negativeCount = await reportRepo.CountDistinctReportersAsync(
                    item.Id,
                    [ItemReportType.NotHappening, ItemReportType.PermanentlyClosed],
                    ct);

                var defaultThreshold = env.IsDevelopment() ? 1 : 2;
                var threshold = int.TryParse(config["Trust:AutoHideReportThreshold"], out var configured) && configured > 0
                    ? configured
                    : defaultThreshold;

                var lowered = Math.Max(0.05f, item.ConfidenceScore - 0.45f);
                item.UpdateVerification(VerificationStatus.FlaggedIssue, lowered, item.SourceName, now);

                if (negativeCount >= threshold)
                {
                    item.UpdateStatus(false);
                    autoDeactivated = true;
                }
            }
            else if (reportType == ItemReportType.WrongDetails)
            {
                var lowered = Math.Max(0.3f, item.ConfidenceScore - 0.15f);
                item.UpdateVerification(item.VerificationStatus, lowered, item.SourceName, now);
            }

            await itemRepo.UpdateAsync(item, ct);
            await unitOfWork.SaveChangesAsync(ct);
            popularityCache.Invalidate();

            return Results.Created(
                $"/items/{Uri.EscapeDataString(item.Id)}",
                new SubmitItemReportResponse(report.Id, ItemResponse.FromDomain(item), autoDeactivated, negativeCount));
        })
        .WithName("SubmitItemReport");

        return routes;
    }
}
