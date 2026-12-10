using Recs.Api.Contracts;
using Recs.Application.Common.Interfaces;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;

namespace Recs.Api.Endpoints;

public static class EventsEndpoint
{
    public static IEndpointRouteBuilder MapEvents(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/events", async (
            SubmitEventRequest request,
            IItemRepository itemRepo,
            IUnitOfWork unitOfWork,
            CancellationToken ct) =>
        {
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

            var id = $"iom-community-{Guid.NewGuid().ToString("N")[..12]}";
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
                isActive: request.IsActive);

            await itemRepo.AddAsync(item, ct);
            await unitOfWork.SaveChangesAsync(ct);

            return Results.Created($"/items/{Uri.EscapeDataString(item.Id)}", ItemResponse.FromDomain(item));
        })
        .WithName("SubmitEvent");

        return routes;
    }
}
