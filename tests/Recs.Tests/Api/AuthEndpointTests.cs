using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Recs.Application.Common.Interfaces;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Infrastructure.Persistence;
using Recs.Tests.Infrastructure;
using Xunit;

namespace Recs.Tests.Api;

public class AuthEndpointTests
{
    [Fact]
    public async Task Register_Login_Me_And_Logout_WorkWithHttpOnlyCookieSession()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = new AuthTestWebApplicationFactory(db);
        using var client = CreateCookieClient(factory);

        // Anonymous /auth/me returns 401 JSON (no HTML login redirect)
        var anonMe = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, anonMe.StatusCode);

        // Register
        var regResp = await client.PostAsJsonAsync("/auth/register", new
        {
            username = "manx-rider",
            email = "Rider@Example.com",
            password = "StrongPassword123!"
        });

        Assert.Equal(HttpStatusCode.Created, regResp.StatusCode);
        Assert.True(regResp.Headers.TryGetValues("Set-Cookie", out var cookies));
        Assert.Contains(cookies, c => c.Contains("recs_auth=") && c.Contains("httponly", StringComparison.OrdinalIgnoreCase));

        var regJson = await regResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("passwordHash", regJson, StringComparison.OrdinalIgnoreCase);

        using var regDoc = JsonDocument.Parse(regJson);
        var userId = regDoc.RootElement.GetProperty("id").GetString()!;
        Assert.Equal("manx-rider", regDoc.RootElement.GetProperty("username").GetString());
        Assert.Equal("rider@example.com", regDoc.RootElement.GetProperty("email").GetString());
        Assert.Equal("Member", regDoc.RootElement.GetProperty("role").GetString());

        // /auth/me uses cookie automatically
        var meResp = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);
        using (var meDoc = JsonDocument.Parse(await meResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal(userId, meDoc.RootElement.GetProperty("id").GetString());
        }

        // Duplicate email or username returns 409 Conflict
        var dupEmail = await client.PostAsJsonAsync("/auth/register", new
        {
            username = "different-name",
            email = "rider@example.com",
            password = "StrongPassword123!"
        });
        Assert.Equal(HttpStatusCode.Conflict, dupEmail.StatusCode);

        var dupUser = await client.PostAsJsonAsync("/auth/register", new
        {
            username = "manx-rider",
            email = "other@example.com",
            password = "StrongPassword123!"
        });
        Assert.Equal(HttpStatusCode.Conflict, dupUser.StatusCode);

        // Logout clears cookie
        var logoutResp = await client.PostAsync("/auth/logout", content: null);
        Assert.Equal(HttpStatusCode.OK, logoutResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/auth/me")).StatusCode);

        // Wrong password returns 401
        var badLogin = await client.PostAsJsonAsync("/auth/login", new
        {
            identifier = "rider@example.com",
            password = "WrongPassword!"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, badLogin.StatusCode);

        // Login by username works
        var goodLogin = await client.PostAsJsonAsync("/auth/login", new
        {
            identifier = "manx-rider",
            password = "StrongPassword123!"
        });
        Assert.Equal(HttpStatusCode.OK, goodLogin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/auth/me")).StatusCode);
    }

    [Fact]
    public async Task ChangePassword_VerifiesCurrentPassword_AndUpdatesCredentials()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = new AuthTestWebApplicationFactory(db);
        using var client = CreateCookieClient(factory);

        var reg = await client.PostAsJsonAsync("/auth/register", new
        {
            username = "peel-walker",
            email = "walker@example.com",
            password = "OldPassword123!"
        });
        Assert.Equal(HttpStatusCode.Created, reg.StatusCode);

        var wrongCurrent = await client.PostAsJsonAsync("/auth/change-password", new
        {
            currentPassword = "NotTheOldPassword!",
            newPassword = "NewPassword456!"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongCurrent.StatusCode);

        var okChange = await client.PostAsJsonAsync("/auth/change-password", new
        {
            currentPassword = "OldPassword123!",
            newPassword = "NewPassword456!"
        });
        Assert.Equal(HttpStatusCode.OK, okChange.StatusCode);

        await client.PostAsync("/auth/logout", null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/auth/login", new
        {
            identifier = "walker@example.com",
            password = "OldPassword123!"
        })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/auth/login", new
        {
            identifier = "walker@example.com",
            password = "NewPassword456!"
        })).StatusCode);
    }

    [Fact]
    public async Task PasswordProtectedAccount_BlocksUnauthorizedPreferenceAndRatingMutations()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = new AuthTestWebApplicationFactory(db);

        using var ownerClient = CreateCookieClient(factory);
        using var anonClient = CreateCookieClient(factory);
        using var otherClient = CreateCookieClient(factory);

        var ownerReg = await ownerClient.PostAsJsonAsync("/auth/register", new
        {
            username = "alice-iom",
            email = "alice@example.com",
            password = "Password123!"
        });
        Assert.Equal(HttpStatusCode.Created, ownerReg.StatusCode);
        using var ownerDoc = JsonDocument.Parse(await ownerReg.Content.ReadAsStringAsync());
        var aliceId = ownerDoc.RootElement.GetProperty("id").GetString()!;

        var otherReg = await otherClient.PostAsJsonAsync("/auth/register", new
        {
            username = "bob-iom",
            email = "bob@example.com",
            password = "Password123!"
        });
        Assert.Equal(HttpStatusCode.Created, otherReg.StatusCode);

        // Anonymous cannot overwrite Alice's preferences or rate as Alice
        var anonPref = await anonClient.PutAsJsonAsync($"/users/{aliceId}/preferences", new
        {
            preferredCategories = new[] { "Pub" }
        });
        Assert.Equal(HttpStatusCode.Unauthorized, anonPref.StatusCode);

        var anonRate = await anonClient.PostAsJsonAsync("/rate", new
        {
            userId = aliceId,
            itemId = "item-a",
            score = 5.0
        });
        Assert.Equal(HttpStatusCode.Unauthorized, anonRate.StatusCode);

        // Bob cannot overwrite Alice's preferences or rate as Alice
        var bobPref = await otherClient.PutAsJsonAsync($"/users/{aliceId}/preferences", new
        {
            preferredCategories = new[] { "Pub" }
        });
        Assert.Equal(HttpStatusCode.Forbidden, bobPref.StatusCode);

        var bobRate = await otherClient.PostAsJsonAsync("/rate", new
        {
            userId = aliceId,
            itemId = "item-a",
            score = 1.0
        });
        Assert.Equal(HttpStatusCode.Forbidden, bobRate.StatusCode);

        // Alice can update her own preferences and submit ratings
        var alicePref = await ownerClient.PutAsJsonAsync($"/users/{aliceId}/preferences", new
        {
            preferredCategories = new[] { "Cycling", "Pub" }
        });
        Assert.Equal(HttpStatusCode.OK, alicePref.StatusCode);

        var aliceRate = await ownerClient.PostAsJsonAsync("/rate", new
        {
            userId = aliceId,
            itemId = "item-a",
            score = 5.0
        });
        Assert.Equal(HttpStatusCode.Created, aliceRate.StatusCode);
    }

    [Fact]
    public async Task StrictAuthMode_EnforcesOrganiserRoleForEventsAndStatusModeration()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = new AuthTestWebApplicationFactory(
            db,
            requireAuthForMutations: true,
            organiserInviteCode: "secret-club-code");

        using var anonClient = CreateCookieClient(factory);
        using var memberClient = CreateCookieClient(factory);
        using var organiserClient = CreateCookieClient(factory);

        // Invalid organiser invite code is rejected
        var badCode = await organiserClient.PostAsJsonAsync("/auth/register", new
        {
            username = "bad-org",
            email = "badorg@example.com",
            password = "Password123!",
            organiserCode = "wrong-code"
        });
        Assert.Equal(HttpStatusCode.BadRequest, badCode.StatusCode);

        // Valid organiser registration
        var orgReg = await organiserClient.PostAsJsonAsync("/auth/register", new
        {
            username = "mvw-club",
            email = "club@example.com",
            password = "Password123!",
            organiserCode = "secret-club-code"
        });
        Assert.Equal(HttpStatusCode.Created, orgReg.StatusCode);
        using (var doc = JsonDocument.Parse(await orgReg.Content.ReadAsStringAsync()))
        {
            Assert.Equal("Organiser", doc.RootElement.GetProperty("role").GetString());
        }

        // Standard member registration
        var memReg = await memberClient.PostAsJsonAsync("/auth/register", new
        {
            username = "regular-member",
            email = "member@example.com",
            password = "Password123!"
        });
        Assert.Equal(HttpStatusCode.Created, memReg.StatusCode);

        var eventPayload = new
        {
            name = "Sunday Club Ride",
            category = "Cycling",
            priceTier = "Free",
            location = new { latitude = 54.1489, longitude = -4.4968 },
            eventStart = DateTimeOffset.UtcNow.AddDays(3)
        };

        // Anonymous -> 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.PostAsJsonAsync("/events", eventPayload)).StatusCode);
        // Member -> 403
        Assert.Equal(HttpStatusCode.Forbidden, (await memberClient.PostAsJsonAsync("/events", eventPayload)).StatusCode);
        // Organiser -> 201 with Organiser attribution
        var orgEvent = await organiserClient.PostAsJsonAsync("/events", eventPayload);
        Assert.Equal(HttpStatusCode.Created, orgEvent.StatusCode);
        using (var evDoc = JsonDocument.Parse(await orgEvent.Content.ReadAsStringAsync()))
        {
            Assert.Equal("VerifiedOrganiser", evDoc.RootElement.GetProperty("verificationStatus").GetString());
            Assert.Equal("Organiser: mvw-club", evDoc.RootElement.GetProperty("sourceName").GetString());
        }

        // Item status moderation: Member -> 403, Organiser -> 200
        Assert.Equal(HttpStatusCode.Forbidden, (await memberClient.PatchAsJsonAsync("/items/item-a/status", new { isActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await organiserClient.PatchAsJsonAsync("/items/item-a/status", new { isActive = false })).StatusCode);
    }

    [Fact]
    public async Task AdminCanPromoteUserRole_WhileMemberIsForbidden()
    {
        using var db = new SeededApiTestDatabase();
        using var factory = new AuthTestWebApplicationFactory(db);

        // Seed an Admin directly in the test DB
        using (var scope = factory.Services.CreateScope())
        {
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            var userRepo = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var admin = new User(
                id: "usr-admin-01",
                username: "site-admin",
                email: "admin@example.com",
                passwordHash: hasher.HashPassword("AdminPass123!"),
                role: UserRole.Admin);

            await userRepo.AddAsync(admin);
            await uow.SaveChangesAsync();
        }

        using var memberClient = CreateCookieClient(factory);
        using var adminClient = CreateCookieClient(factory);

        var reg = await memberClient.PostAsJsonAsync("/auth/register", new
        {
            username = "local-club",
            email = "localclub@example.com",
            password = "Password123!"
        });
        Assert.Equal(HttpStatusCode.Created, reg.StatusCode);
        using var regDoc = JsonDocument.Parse(await reg.Content.ReadAsStringAsync());
        var memberId = regDoc.RootElement.GetProperty("id").GetString()!;

        // Member cannot promote themselves
        var selfPromote = await memberClient.PatchAsJsonAsync($"/auth/users/{memberId}/role", new { role = "Organiser" });
        Assert.Equal(HttpStatusCode.Forbidden, selfPromote.StatusCode);

        // Admin signs in and promotes member to Organiser
        var adminLogin = await adminClient.PostAsJsonAsync("/auth/login", new
        {
            identifier = "admin@example.com",
            password = "AdminPass123!"
        });
        Assert.Equal(HttpStatusCode.OK, adminLogin.StatusCode);

        var promote = await adminClient.PatchAsJsonAsync($"/auth/users/{memberId}/role", new { role = "Organiser" });
        Assert.Equal(HttpStatusCode.OK, promote.StatusCode);
        using var promotedDoc = JsonDocument.Parse(await promote.Content.ReadAsStringAsync());
        Assert.Equal("Organiser", promotedDoc.RootElement.GetProperty("role").GetString());
    }

    private static HttpClient CreateCookieClient(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private sealed class AuthTestWebApplicationFactory : WebApplicationFactory<Program>
    {
        private readonly SeededApiTestDatabase _db;
        private readonly bool _requireAuthForMutations;
        private readonly string? _organiserInviteCode;

        public AuthTestWebApplicationFactory(
            SeededApiTestDatabase db,
            bool requireAuthForMutations = false,
            string? organiserInviteCode = null)
        {
            _db = db;
            _requireAuthForMutations = requireAuthForMutations;
            _organiserInviteCode = organiserInviteCode;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", "Data Source=unused-auth-tests.db");
            builder.UseSetting("ModelPath", "recs-model-does-not-exist.zip");
            builder.UseSetting("Auth:RequireAuthForMutations", _requireAuthForMutations.ToString());
            if (_organiserInviteCode is not null)
            {
                builder.UseSetting("Auth:OrganiserInviteCode", _organiserInviteCode);
            }

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<RecsDbContext>>();
                services.RemoveAll<RecsDbContext>();

                var options = _db.CreateOptions();
                services.AddSingleton(options);
                services.AddScoped(sp => new RecsDbContext(sp.GetRequiredService<DbContextOptions<RecsDbContext>>()));
            });
        }
    }
}
