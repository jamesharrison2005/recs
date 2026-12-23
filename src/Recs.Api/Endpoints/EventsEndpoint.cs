using Recs.Api.Contracts;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Application.Services;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;

namespace Recs.Api.Endpoints;

public static class EventsEndpoint
{
    private static readonly GeoLocation DefaultDouglasLocation = new(54.1523, -4.4861);

    public static IEndpointRouteBuilder MapEvents(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/events", async (
            SubmitEventRequest request,
            HttpContext httpContext,
            IItemRepository itemRepo,
            IUnitOfWork unitOfWork,
            AuthOptions authOptions,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            if (AuthHelpers.CheckOrganiserAccess(httpContext.User, authOptions) is { } denied)
                return denied;

            if (string.IsNullOrWhiteSpace(request.Name))
                return Results.BadRequest(new { error = "name is required." });

            if (string.IsNullOrWhiteSpace(request.Category))
                return Results.BadRequest(new { error = "category is required." });

            if (request.Location is null)
                return Results.BadRequest(new { error = "location is required." });

            var lat = request.Location.Latitude;
            var lon = request.Location.Longitude;
            if (double.IsNaN(lat) || double.IsInfinity(lat) || lat is < -90.0 or > 90.0)
                return Results.BadRequest(new { error = "location.latitude must be between -90 and 90." });

            if (double.IsNaN(lon) || double.IsInfinity(lon) || lon is < -180.0 or > 180.0)
                return Results.BadRequest(new { error = "location.longitude must be between -180 and 180." });

            if (request.EventEnd.HasValue && request.EventEnd.Value < request.EventStart)
                return Results.BadRequest(new { error = "eventEnd cannot be earlier than eventStart." });

            var priceTier = PriceTier.Free;
            if (!string.IsNullOrWhiteSpace(request.PriceTier))
            {
                if (!Enum.TryParse<PriceTier>(request.PriceTier.Trim(), ignoreCase: true, out var parsedTier))
                {
                    return Results.BadRequest(new
                    {
                        error = $"Invalid price tier '{request.PriceTier}'. Valid values: {string.Join(", ", Enum.GetNames<PriceTier>())}."
                    });
                }
                priceTier = parsedTier;
            }

            var now = timeProvider.GetUtcNow();
            var id = $"iom-community-{Guid.NewGuid().ToString("N")[..12]}";
            var signedInUsername = AuthHelpers.GetAuthenticatedUsername(httpContext.User);
            var isOrganiser = AuthHelpers.IsOrganiserOrAdmin(httpContext.User);
            var sourceName = signedInUsername is null
                ? "Community / Organiser Submission"
                : isOrganiser
                    ? $"Organiser: {signedInUsername}"
                    : $"Community: {signedInUsername}";
            var verificationStatus = signedInUsername is null || isOrganiser
                ? VerificationStatus.VerifiedOrganiser
                : VerificationStatus.OfficialListing;
            var confidence = signedInUsername is null || isOrganiser ? 0.95f : 0.80f;

            var item = Item.CreateEvent(
                id: id,
                name: request.Name,
                category: request.Category,
                priceTier: priceTier,
                location: new GeoLocation(lat, lon),
                eventStart: request.EventStart,
                eventEnd: request.EventEnd,
                tags: request.Tags,
                description: request.Description,
                isActive: request.IsActive,
                verificationStatus: verificationStatus,
                confidenceScore: confidence,
                sourceName: sourceName,
                lastVerifiedAt: now);

            await itemRepo.AddAsync(item, ct);
            await unitOfWork.SaveChangesAsync(ct);

            return Results.Created($"/items/{Uri.EscapeDataString(item.Id)}", ItemResponse.FromDomain(item));
        })
        .WithName("SubmitEvent");

        routes.MapPost("/events/import-ical", async (
            ImportIcalRequest request,
            HttpContext httpContext,
            IItemRepository itemRepo,
            IUnitOfWork unitOfWork,
            AuthOptions authOptions,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            if (AuthHelpers.CheckOrganiserAccess(httpContext.User, authOptions) is { } denied)
                return denied;

            if (string.IsNullOrWhiteSpace(request.IcsContent))
                return Results.BadRequest(new { error = "icsContent is required." });

            var parsedEvents = IcalEventParser.Parse(request.IcsContent);
            if (parsedEvents.Count == 0)
                return Results.BadRequest(new { error = "No valid VEVENT entries were found in the supplied .ics content." });

            var priceTier = PriceTier.Free;
            if (!string.IsNullOrWhiteSpace(request.PriceTier) &&
                Enum.TryParse<PriceTier>(request.PriceTier.Trim(), ignoreCase: true, out var parsedTier))
            {
                priceTier = parsedTier;
            }

            var fallbackLocation = DefaultDouglasLocation;
            if (request.DefaultLocation is not null)
            {
                var lat = request.DefaultLocation.Latitude;
                var lon = request.DefaultLocation.Longitude;
                if (double.IsNaN(lat) || double.IsInfinity(lat) || lat is < -90.0 or > 90.0 ||
                    double.IsNaN(lon) || double.IsInfinity(lon) || lon is < -180.0 or > 180.0)
                {
                    return Results.BadRequest(new { error = "defaultLocation coordinates are out of range." });
                }
                fallbackLocation = new GeoLocation(lat, lon);
            }

            var now = timeProvider.GetUtcNow();
            var imported = new List<ItemResponse>();
            int skippedCancelled = 0;

            foreach (var ev in parsedEvents)
            {
                if (ev.IsCancelled)
                {
                    skippedCancelled++;
                    continue;
                }

                var location = ev.Latitude.HasValue && ev.Longitude.HasValue
                    ? new GeoLocation(ev.Latitude.Value, ev.Longitude.Value)
                    : fallbackLocation;

                var category = !string.IsNullOrWhiteSpace(request.Category)
                    ? request.Category.Trim()
                    : (ev.Categories.FirstOrDefault() ?? "Community");

                var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ical-import" };
                if (request.Tags is not null)
                {
                    foreach (var t in request.Tags.Where(x => !string.IsNullOrWhiteSpace(x)))
                        tags.Add(t.Trim().ToLowerInvariant());
                }
                foreach (var c in ev.Categories)
                    tags.Add(c.Trim().ToLowerInvariant());

                var descParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(ev.Description))
                    descParts.Add(ev.Description.Trim());
                if (!string.IsNullOrWhiteSpace(ev.Location))
                    descParts.Add($"Location: {ev.Location.Trim()}");
                if (!string.IsNullOrWhiteSpace(ev.Url))
                    descParts.Add($"More info: {ev.Url.Trim()}");

                var id = $"iom-ical-{Guid.NewGuid().ToString("N")[..12]}";
                var signedInUsername = AuthHelpers.GetAuthenticatedUsername(httpContext.User);
                var isOrganiser = AuthHelpers.IsOrganiserOrAdmin(httpContext.User);
                var importSource = signedInUsername is null
                    ? "Calendar / Facebook .ics Import"
                    : isOrganiser
                        ? $"Organiser .ics ({signedInUsername})"
                        : $"Community .ics ({signedInUsername})";
                var item = Item.CreateEvent(
                    id: id,
                    name: ev.Summary,
                    category: category,
                    priceTier: priceTier,
                    location: location,
                    eventStart: ev.Start,
                    eventEnd: ev.End,
                    tags: tags,
                    description: descParts.Count > 0 ? string.Join(" | ", descParts) : null,
                    isActive: true,
                    verificationStatus: signedInUsername is null || isOrganiser
                        ? VerificationStatus.VerifiedOrganiser
                        : VerificationStatus.OfficialListing,
                    confidenceScore: signedInUsername is null || isOrganiser ? 0.95f : 0.80f,
                    sourceName: importSource,
                    lastVerifiedAt: now);

                await itemRepo.AddAsync(item, ct);
                imported.Add(ItemResponse.FromDomain(item));
            }

            await unitOfWork.SaveChangesAsync(ct);

            return Results.Created(
                "/items?type=Event&upcomingOnly=true",
                new ImportIcalResponse(imported.Count, skippedCancelled, imported));
        })
        .WithName("ImportIcalEvents");

        return routes;
    }
}
