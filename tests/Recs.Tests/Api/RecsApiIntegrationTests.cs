using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Domain.ValueObjects;
using Recs.Infrastructure.Persistence;
using Recs.Tests.Infrastructure;
using Xunit;

namespace Recs.Tests.Api;

/// <summary>
/// Exercises the real HTTP pipeline against a seeded in-memory SQLite database.
/// The trained model is deliberately disabled (nonexistent <c>ModelPath</c>) so scoring
/// falls back to the deterministic popularity order: item-a &gt; item-c &gt; item-b &gt; item-d.
/// </summary>
public class RecsApiIntegrationTests
{
    private const string PopularityOrder = "item-a,item-c,item-b,item-d";

    [Fact]
    public async Task Recommend_Unknown_User_Returns_Top_Popular_Items_With_Score_And_Source()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/recommendations/unknown-user?n=2");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entries = await ReadRecommendationsAsync(response);
        Assert.Equal(2, entries.Count);
        Assert.Equal(PopularityOrder.Split(',').Take(2), entries.Select(e => e.ItemId));
        Assert.All(entries, e =>
        {
            Assert.Equal("Popularity", e.Source);
            Assert.Equal("Restaurant", e.ItemType);
            Assert.True(e.Score > 0);
        });
        Assert.True(entries[0].Score >= entries[1].Score);
    }

    [Fact]
    public async Task Recommend_Known_User_Excludes_Rated_Items()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/recommendations/user-1?n=5");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entries = await ReadRecommendationsAsync(response);
        // user-1 rated item-a and item-b; item-e is unrated so the popularity fallback never emits it.
        Assert.Equal(new[] { "item-c", "item-d" }, entries.Select(e => e.ItemId));
    }

    [Fact]
    public async Task Recommend_Honours_N_Parameter()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/recommendations/unknown-user?n=3");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entries = await ReadRecommendationsAsync(response);
        Assert.Equal(3, entries.Count);
    }

    [Fact]
    public async Task Recommend_Filters_By_Category()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/recommendations/unknown-user?n=5&itemType=Pub");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entries = await ReadRecommendationsAsync(response);
        Assert.Equal(new[] { "item-c", "item-d" }, entries.Select(e => e.ItemId));
    }

    [Fact]
    public async Task Recommend_Empty_UserId_Returns_BadRequest()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/recommendations/%20?n=2");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Recommend_Invalid_N_Returns_BadRequest()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/recommendations/unknown-user?n=0");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetItems_Returns_Paginated_And_Filtered_Items()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/items?category=Pub&limit=1&offset=0");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(2, doc.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("limit").GetInt32());
        var items = doc.RootElement.GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal("item-c", items[0].GetProperty("id").GetString());
        Assert.Equal("Restaurant", items[0].GetProperty("type").GetString());
        Assert.Equal("Budget", items[0].GetProperty("priceTier").GetString());
    }

    [Fact]
    public async Task GetItems_Search_Matches_Name()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/items?search=Item%20E");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(1, doc.RootElement.GetProperty("total").GetInt32());
        Assert.Equal("item-e", doc.RootElement.GetProperty("items")[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task GetItemById_Returns_Item_Or_NotFound()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var ok = await client.GetAsync("/items/item-a");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using var doc = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
        Assert.Equal("Item A", doc.RootElement.GetProperty("name").GetString());

        var notFound = await client.GetAsync("/items/does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
    }

    [Fact]
    public async Task Rate_Creates_Updates_And_Refreshes_Recommendations()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        // Warm the popularity cache first (item-e is unrated so not returned yet).
        var before = await client.GetAsync("/recommendations/new-user?n=5");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        var beforeIds = (await ReadRecommendationsAsync(before)).Select(e => e.ItemId).ToList();
        Assert.DoesNotContain("item-e", beforeIds);
        Assert.Contains("item-a", beforeIds);

        // New user rates item-a -> auto-creates user, returns 201 Created.
        var createResp = await client.PostAsJsonAsync("/rate", new
        {
            userId = "new-user",
            itemId = "item-a",
            score = 5.0f,
            review = "Loved it"
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        using (var createdDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync()))
        {
            Assert.False(createdDoc.RootElement.GetProperty("updated").GetBoolean());
            Assert.Equal(5.0f, createdDoc.RootElement.GetProperty("score").GetSingle());
        }

        // Subsequent recommendations for new-user must exclude item-a.
        var afterRate = await client.GetAsync("/recommendations/new-user?n=5");
        var afterRateIds = (await ReadRecommendationsAsync(afterRate)).Select(e => e.ItemId).ToList();
        Assert.DoesNotContain("item-a", afterRateIds);

        // Rating the same item again updates in-place (200 OK, updated: true).
        var updateResp = await client.PostAsJsonAsync("/rate", new
        {
            userId = "new-user",
            itemId = "item-a",
            score = 3.5f,
            review = "Second visit was fine"
        });
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        using (var updatedDoc = JsonDocument.Parse(await updateResp.Content.ReadAsStringAsync()))
        {
            Assert.True(updatedDoc.RootElement.GetProperty("updated").GetBoolean());
            Assert.Equal(3.5f, updatedDoc.RootElement.GetProperty("score").GetSingle());
        }

        // Rating previously-unrated item-e invalidates popularity cache so unknown users now see it.
        var rateItemE = await client.PostAsJsonAsync("/rate", new
        {
            userId = "user-1",
            itemId = "item-e",
            score = 5.0f
        });
        Assert.Equal(HttpStatusCode.Created, rateItemE.StatusCode);

        var afterCacheInvalidation = await client.GetAsync("/recommendations/another-unknown?n=5");
        var refreshedIds = (await ReadRecommendationsAsync(afterCacheInvalidation)).Select(e => e.ItemId).ToList();
        Assert.Contains("item-e", refreshedIds);
    }

    [Fact]
    public async Task Rate_Validates_Score_And_Item_Existence()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var badScore = await client.PostAsJsonAsync("/rate", new
        {
            userId = "user-1",
            itemId = "item-a",
            score = 6.0f
        });
        Assert.Equal(HttpStatusCode.BadRequest, badScore.StatusCode);

        var missingItem = await client.PostAsJsonAsync("/rate", new
        {
            userId = "user-1",
            itemId = "missing-item",
            score = 4.0f
        });
        Assert.Equal(HttpStatusCode.NotFound, missingItem.StatusCode);
    }

    [Fact]
    public async Task UserPreferences_Create_Update_And_Drive_ContentBased_Recommendations()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var missing = await client.GetAsync("/users/pref-user");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // Create user with Pub preference and home location near seeded items (54.15, -4.48).
        var putCreate = await client.PutAsJsonAsync("/users/pref-user/preferences", new
        {
            username = "Preference Tester",
            homeLocation = new { latitude = 54.15, longitude = -4.48 },
            preferredCategories = new[] { "Pub" },
            preferredPriceTiers = new[] { "Budget" },
            maxTravelDistanceKm = 5.0
        });
        Assert.Equal(HttpStatusCode.Created, putCreate.StatusCode);

        var profile = await client.GetAsync("/users/pref-user");
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        using (var profileDoc = JsonDocument.Parse(await profile.Content.ReadAsStringAsync()))
        {
            Assert.Equal("pref-user", profileDoc.RootElement.GetProperty("id").GetString());
            Assert.Equal(5.0, profileDoc.RootElement.GetProperty("preferences").GetProperty("maxTravelDistanceKm").GetDouble());
        }

        // Cold-start recommendations should prioritize Pub items via ContentBased and include distanceKm.
        var recs = await client.GetAsync("/recommendations/pref-user?n=2");
        Assert.Equal(HttpStatusCode.OK, recs.StatusCode);
        var entries = await ReadRecommendationsAsync(recs);
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e =>
        {
            Assert.Equal("ContentBased", e.Source);
            Assert.NotNull(e.DistanceKm);
            Assert.True(e.DistanceKm <= 5.0);
        });
        Assert.Contains(entries, e => e.ItemId == "item-c");
        Assert.Contains(entries, e => e.ItemId == "item-d");

        // Updating existing user returns 200 OK.
        var putUpdate = await client.PutAsJsonAsync("/users/pref-user/preferences", new
        {
            preferredCategories = new[] { "Cafe" },
            maxTravelDistanceKm = 10.0
        });
        Assert.Equal(HttpStatusCode.OK, putUpdate.StatusCode);
    }

    [Fact]
    public async Task Recommend_WithLocationQuery_EnforcesMaxDistance_AndValidatesCoordinates()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        // Seeded items are at (54.15, -4.48). Querying from London (51.5072, -0.1276) with maxDistanceKm=10 returns empty.
        var farResp = await client.GetAsync("/recommendations/unknown-user?n=5&lat=51.5072&lon=-0.1276&maxDistanceKm=10");
        Assert.Equal(HttpStatusCode.OK, farResp.StatusCode);
        var farEntries = await ReadRecommendationsAsync(farResp);
        Assert.Empty(farEntries);

        // Querying from Douglas (54.15, -4.48) with maxDistanceKm=5 returns nearby items with distanceKm populated.
        var nearResp = await client.GetAsync("/recommendations/unknown-user?n=2&lat=54.15&lon=-4.48&maxDistanceKm=5");
        Assert.Equal(HttpStatusCode.OK, nearResp.StatusCode);
        var nearEntries = await ReadRecommendationsAsync(nearResp);
        Assert.Equal(2, nearEntries.Count);
        Assert.All(nearEntries, e => Assert.Equal(0.0, e.DistanceKm));

        // Providing lat without lon -> 400 BadRequest.
        var invalidCoords = await client.GetAsync("/recommendations/unknown-user?lat=54.15");
        Assert.Equal(HttpStatusCode.BadRequest, invalidCoords.StatusCode);

        // Non-positive maxDistanceKm -> 400 BadRequest.
        var invalidDistance = await client.GetAsync("/recommendations/unknown-user?lat=54.15&lon=-4.48&maxDistanceKm=0");
        Assert.Equal(HttpStatusCode.BadRequest, invalidDistance.StatusCode);
    }

    [Fact]
    public async Task UserPreferences_RejectsInvalidPriceTierOrDistance()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var badTier = await client.PutAsJsonAsync("/users/u-bad/preferences", new
        {
            preferredPriceTiers = new[] { "NotATier" }
        });
        Assert.Equal(HttpStatusCode.BadRequest, badTier.StatusCode);

        var badDist = await client.PutAsJsonAsync("/users/u-bad/preferences", new
        {
            maxTravelDistanceKm = -2.0
        });
        Assert.Equal(HttpStatusCode.BadRequest, badDist.StatusCode);
    }

    [Fact]
    public async Task SubmitEvent_And_BrowseUpcomingEvents_And_RecommendGrassrootsSports()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        // Submit an upcoming local Isle of Man football match (near Douglas) and a past event.
        var upcomingStart = DateTimeOffset.UtcNow.AddDays(3);
        var createUpcoming = await client.PostAsJsonAsync("/events", new
        {
            name = "FC Isle of Man Saturday Match",
            category = "Sports",
            priceTier = "Budget",
            location = new { latitude = 54.1476, longitude = -4.4995 },
            eventStart = upcomingStart,
            eventEnd = upcomingStart.AddHours(2),
            tags = new[] { "football", "spectator", "douglas" },
            description = "Evening fixture at The Bowl"
        });
        Assert.Equal(HttpStatusCode.Created, createUpcoming.StatusCode);
        string upcomingId;
        using (var doc = JsonDocument.Parse(await createUpcoming.Content.ReadAsStringAsync()))
        {
            upcomingId = doc.RootElement.GetProperty("id").GetString()!;
            Assert.Equal("Event", doc.RootElement.GetProperty("type").GetString());
        }

        var pastStart = DateTimeOffset.UtcNow.AddDays(-5);
        var createPast = await client.PostAsJsonAsync("/events", new
        {
            name = "Finished Cup Tie",
            category = "Sports",
            priceTier = "Free",
            location = new { latitude = 54.1476, longitude = -4.4995 },
            eventStart = pastStart,
            eventEnd = pastStart.AddHours(2)
        });
        Assert.Equal(HttpStatusCode.Created, createPast.StatusCode);

        // Browse upcoming events within 5 km of Douglas -> only the upcoming match appears.
        var browseResp = await client.GetAsync("/items?type=Event&upcomingOnly=true&lat=54.1523&lon=-4.4861&maxDistanceKm=5");
        Assert.Equal(HttpStatusCode.OK, browseResp.StatusCode);
        using (var browseDoc = JsonDocument.Parse(await browseResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal(1, browseDoc.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(upcomingId, browseDoc.RootElement.GetProperty("items")[0].GetProperty("id").GetString());
        }

        // A user in Douglas who likes Sports + football gets the 0-rating grassroots match ranked #1.
        var prefResp = await client.PutAsJsonAsync("/users/sports-fan/preferences", new
        {
            homeLocation = new { latitude = 54.1523, longitude = -4.4861 },
            preferredCategories = new[] { "Sports" },
            preferredTags = new[] { "football" },
            maxTravelDistanceKm = 10.0
        });
        Assert.Equal(HttpStatusCode.Created, prefResp.StatusCode);

        var recsResp = await client.GetAsync("/recommendations/sports-fan?n=3");
        Assert.Equal(HttpStatusCode.OK, recsResp.StatusCode);
        var recs = await ReadRecommendationsAsync(recsResp);
        Assert.NotEmpty(recs);
        Assert.Equal(upcomingId, recs[0].ItemId);
        Assert.Equal("ContentBased", recs[0].Source);
        Assert.NotNull(recs[0].DistanceKm);
        Assert.True(recs[0].DistanceKm <= 5.0);

        // Invalid eventEnd < eventStart returns 400 BadRequest.
        var badEvent = await client.PostAsJsonAsync("/events", new
        {
            name = "Bad Dates",
            category = "Sports",
            location = new { latitude = 54.15, longitude = -4.48 },
            eventStart = upcomingStart,
            eventEnd = upcomingStart.AddHours(-1)
        });
        Assert.Equal(HttpStatusCode.BadRequest, badEvent.StatusCode);
    }

    [Fact]
    public async Task Root_ServesLightweightWebUi()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Recs · Isle of Man", html);
    }

    [Fact]
    public async Task GetUserRatings_ReturnsRatedItems_AndTravelModeParamsWork()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var ratingsResp = await client.GetAsync("/users/user-1/ratings");
        Assert.Equal(HttpStatusCode.OK, ratingsResp.StatusCode);
        using (var doc = JsonDocument.Parse(await ratingsResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal(2, doc.RootElement.GetArrayLength());
            var ratedIds = doc.RootElement.EnumerateArray()
                .Select(e => e.GetProperty("item").GetProperty("id").GetString())
                .ToList();
            Assert.Contains("item-a", ratedIds);
            Assert.Contains("item-b", ratedIds);
        }

        // Valid travelMode + maxTravelMinutes returns estimatedTravelMinutes, travelMode, and reasons.
        var walkResp = await client.GetAsync("/recommendations/unknown-user?n=2&lat=54.15&lon=-4.48&travelMode=Walk&maxTravelMinutes=10");
        Assert.Equal(HttpStatusCode.OK, walkResp.StatusCode);
        using (var walkDoc = JsonDocument.Parse(await walkResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal(2, walkDoc.RootElement.GetArrayLength());
            Assert.Equal("Walk", walkDoc.RootElement[0].GetProperty("travelMode").GetString());
            Assert.Equal(0, walkDoc.RootElement[0].GetProperty("estimatedTravelMinutes").GetInt32());
            Assert.True(walkDoc.RootElement[0].GetProperty("reasons").GetArrayLength() > 0);
        }

        // Invalid travelMode returns 400 BadRequest.
        var badMode = await client.GetAsync("/recommendations/unknown-user?travelMode=Helicopter");
        Assert.Equal(HttpStatusCode.BadRequest, badMode.StatusCode);
    }

    [Fact]
    public async Task Health_ReturnsHealthyStatusAndCatalogCounts()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var resp = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("Healthy", doc.RootElement.GetProperty("status").GetString());
        Assert.False(doc.RootElement.GetProperty("modelLoaded").GetBoolean());
        Assert.Equal(5, doc.RootElement.GetProperty("catalog").GetProperty("activeItems").GetInt32());
        Assert.Equal(3, doc.RootElement.GetProperty("catalog").GetProperty("users").GetInt32());
    }

    [Fact]
    public async Task PatchItemStatus_DeactivatesClosedVenue_AndExcludesFromItemsAndRecommendations()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        // Warm the popularity cache first: item-a is normally #1.
        var beforeRecs = await client.GetAsync("/recommendations/unknown-user?n=5");
        Assert.Equal(HttpStatusCode.OK, beforeRecs.StatusCode);
        var beforeIds = (await ReadRecommendationsAsync(beforeRecs)).Select(r => r.ItemId).ToList();
        Assert.Contains("item-a", beforeIds);

        // Mark item-a as permanently closed via PATCH /items/{id}/status.
        var patchResp = await client.PatchAsJsonAsync("/items/item-a/status", new
        {
            isActive = false,
            reason = "Permanently closed"
        });
        Assert.Equal(HttpStatusCode.OK, patchResp.StatusCode);
        using (var patchDoc = JsonDocument.Parse(await patchResp.Content.ReadAsStringAsync()))
        {
            Assert.False(patchDoc.RootElement.GetProperty("isActive").GetBoolean());
        }

        // item-a must no longer appear in GET /items or GET /recommendations/{userId}.
        var browseResp = await client.GetAsync("/items?limit=20");
        using (var browseDoc = JsonDocument.Parse(await browseResp.Content.ReadAsStringAsync()))
        {
            var ids = browseDoc.RootElement.GetProperty("items").EnumerateArray()
                .Select(i => i.GetProperty("id").GetString())
                .ToList();
            Assert.DoesNotContain("item-a", ids);
        }

        var afterRecs = await client.GetAsync("/recommendations/unknown-user?n=5");
        var afterIds = (await ReadRecommendationsAsync(afterRecs)).Select(r => r.ItemId).ToList();
        Assert.DoesNotContain("item-a", afterIds);

        // Unknown item ID returns 404 NotFound.
        var missingResp = await client.PatchAsJsonAsync("/items/does-not-exist/status", new { isActive = false });
        Assert.Equal(HttpStatusCode.NotFound, missingResp.StatusCode);
    }

    [Fact]
    public async Task ItemReports_ConfirmBoostsTrust_AndNotHappeningAutoDeactivates()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        // Confirm item-c -> boosts confidence and promotes to VerifiedOrganiser.
        var confirmResp = await client.PostAsJsonAsync("/items/item-c/reports", new
        {
            reportType = "ConfirmedHappening",
            userId = "local-1",
            comment = "Visited tonight, open as advertised"
        });
        Assert.Equal(HttpStatusCode.Created, confirmResp.StatusCode);
        using (var doc = JsonDocument.Parse(await confirmResp.Content.ReadAsStringAsync()))
        {
            Assert.False(doc.RootElement.GetProperty("autoDeactivated").GetBoolean());
            var item = doc.RootElement.GetProperty("item");
            Assert.Equal("VerifiedOrganiser", item.GetProperty("verificationStatus").GetString());
            Assert.True(item.GetProperty("confidenceScore").GetSingle() > 0.7f);
        }

        // VerifiedOnly filter returns the newly verified item-c and excludes unverified items.
        var verifiedItems = await client.GetAsync("/items?verifiedOnly=true");
        Assert.Equal(HttpStatusCode.OK, verifiedItems.StatusCode);
        using (var doc = JsonDocument.Parse(await verifiedItems.Content.ReadAsStringAsync()))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("total").GetInt32());
            Assert.Equal("item-c", doc.RootElement.GetProperty("items")[0].GetProperty("id").GetString());
        }

        // Report item-a as NotHappening -> in Development (threshold 1), immediately deactivates it.
        var flagResp = await client.PostAsJsonAsync("/items/item-a/reports", new
        {
            reportType = "NotHappening",
            userId = "local-1",
            comment = "Cancelled on Facebook"
        });
        Assert.Equal(HttpStatusCode.Created, flagResp.StatusCode);
        using (var doc = JsonDocument.Parse(await flagResp.Content.ReadAsStringAsync()))
        {
            Assert.True(doc.RootElement.GetProperty("autoDeactivated").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("item").GetProperty("isActive").GetBoolean());
        }

        var recsAfter = await client.GetAsync("/recommendations/unknown-user?n=5");
        var recIds = (await ReadRecommendationsAsync(recsAfter)).Select(r => r.ItemId).ToList();
        Assert.DoesNotContain("item-a", recIds);
    }

    [Fact]
    public async Task ImportIcalEndpoint_ImportsFacebookStyleIcs_AndSkipsCancelledEvents()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        const string sampleIcs = """
            BEGIN:VCALENDAR
            VERSION:2.0
            BEGIN:VEVENT
            UID:fb-ride-101@facebook.com
            SUMMARY:Manx Viking Wheelers Sunday Group Ride
            DTSTART:20261220T090000Z
            DTEND:20261220T120000Z
            LOCATION:TT Grandstand, Douglas
            DESCRIPTION:Steady 50km island loop — coffee stop in Peel.
            URL:https://www.facebook.com/events/123456
            END:VEVENT
            BEGIN:VEVENT
            UID:fb-ride-cancelled@facebook.com
            SUMMARY:Rain-Cancelled Ride
            STATUS:CANCELLED
            DTSTART:20261221T090000Z
            DTEND:20261221T110000Z
            END:VEVENT
            END:VCALENDAR
            """;

        var resp = await client.PostAsJsonAsync("/events/import-ical", new
        {
            icsContent = sampleIcs,
            category = "Cycling",
            defaultLocation = new { latitude = 54.1678, longitude = -4.4777 },
            tags = new[] { "cycling", "facebook-event" }
        });

        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal(1, doc.RootElement.GetProperty("importedCount").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("skippedCancelledCount").GetInt32());
        var ev = doc.RootElement.GetProperty("events")[0];
        Assert.Equal("Manx Viking Wheelers Sunday Group Ride", ev.GetProperty("name").GetString());
        Assert.Equal("Cycling", ev.GetProperty("category").GetString());
        Assert.Equal("VerifiedOrganiser", ev.GetProperty("verificationStatus").GetString());
    }

    [Fact]
    public async Task WeatherEndpoint_ReturnsCurrentWeather_AndValidatesCoordinates()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);
        using var client = factory.CreateClient();

        var ok = await client.GetAsync("/weather?lat=54.1523&lon=-4.4861");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using (var doc = JsonDocument.Parse(await ok.Content.ReadAsStringAsync()))
        {
            Assert.True(doc.RootElement.GetProperty("available").GetBoolean());
            Assert.Equal("Moderate rain", doc.RootElement.GetProperty("summary").GetString());
            Assert.Equal("IndoorBoost", doc.RootElement.GetProperty("recommendationMode").GetString());
        }

        var bad = await client.GetAsync("/weather?lat=54.15");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task GetItems_MultiTokenSearch_AndIncludePastEventsFalse_ReturnsRelevantUpcomingAndNonEventItems()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = CreateFactory(db);

        using (var scope = factory.Services.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IItemRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            await repo.AddAsync(Recs.Domain.Entities.Item.CreateEvent(
                id: "ev-hockey-upcoming",
                name: "Manx Hockey Fixtures — NSC",
                category: "Sports",
                priceTier: Recs.Domain.Enums.PriceTier.Free,
                location: new GeoLocation(54.1473, -4.4999),
                eventStart: DateTimeOffset.UtcNow.AddDays(3),
                eventEnd: DateTimeOffset.UtcNow.AddDays(3).AddHours(3),
                tags: ["hockey", "douglas"]));

            await repo.AddAsync(Recs.Domain.Entities.Item.CreateEvent(
                id: "ev-hockey-past",
                name: "Last Month Hockey Tournament",
                category: "Sports",
                priceTier: Recs.Domain.Enums.PriceTier.Free,
                location: new GeoLocation(54.1473, -4.4999),
                eventStart: DateTimeOffset.UtcNow.AddDays(-20),
                eventEnd: DateTimeOffset.UtcNow.AddDays(-20).AddHours(3),
                tags: ["hockey", "douglas"]));

            await repo.AddAsync(Recs.Domain.Entities.Item.CreateActivity(
                id: "act-hockey-pitch",
                name: "NSC Astro Pitch",
                category: "Sports",
                priceTier: Recs.Domain.Enums.PriceTier.Budget,
                location: new GeoLocation(54.1473, -4.4999),
                tags: ["astro", "douglas"],
                description: "Floodlit pitch for local hockey clubs."));

            await uow.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        var resp = await client.GetAsync("/items?search=hockey+douglas&includePastEvents=false");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var ids = doc.RootElement.GetProperty("items")
            .EnumerateArray()
            .Select(e => e.GetProperty("id").GetString())
            .ToList();

        Assert.Equal(new[] { "ev-hockey-upcoming", "act-hockey-pitch" }, ids);
    }

    private static WebApplicationFactory<Program> CreateFactory(SeededApiTestDatabase db) =>
        new TestWebApplicationFactory(db);

    private static async Task<IReadOnlyList<(string ItemId, string ItemType, float Score, string Source, double? DistanceKm)>> ReadRecommendationsAsync(
        HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(json);
        var results = new List<(string, string, float, string, double?)>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var item = element.GetProperty("item");
            var id = item.GetProperty("id").GetString()!;
            var type = item.GetProperty("type").GetString()!;
            var score = element.GetProperty("score").GetSingle();
            var source = element.GetProperty("source").GetString()!;
            double? distanceKm = element.TryGetProperty("distanceKm", out var distProp) && distProp.ValueKind == JsonValueKind.Number
                ? distProp.GetDouble()
                : null;
            results.Add((id, type, score, source, distanceKm));
        }
        return results;
    }

    private sealed class TestWebApplicationFactory : WebApplicationFactory<Program>
    {
        private readonly SeededApiTestDatabase _db;

        public TestWebApplicationFactory(SeededApiTestDatabase db) => _db = db;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Disable the trained model so popularity order is deterministic, and point the
            // connection string at a path that is never opened.
            builder.UseSetting("ConnectionStrings:DefaultConnection", "Data Source=unused-integration-tests.db");
            builder.UseSetting("ModelPath", "recs-model-does-not-exist.zip");

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<RecsDbContext>>();
                services.RemoveAll<RecsDbContext>();

                var options = _db.CreateOptions();
                services.AddSingleton(options);
                services.AddScoped(sp => new RecsDbContext(sp.GetRequiredService<DbContextOptions<RecsDbContext>>()));
                services.RemoveAll<IWeatherService>();
                services.AddSingleton<IWeatherService>(new StubWeatherService(
                    new WeatherSnapshot(9.2, 1.4, 38.0, 63, DateTimeOffset.UtcNow)));
            });
        }
    }

    private sealed class StubWeatherService : IWeatherService
    {
        private readonly WeatherSnapshot _snapshot;
        public StubWeatherService(WeatherSnapshot snapshot) => _snapshot = snapshot;
        public Task<WeatherSnapshot?> GetCurrentWeatherAsync(GeoLocation location, CancellationToken cancellationToken = default)
            => Task.FromResult<WeatherSnapshot?>(_snapshot);
    }
}
