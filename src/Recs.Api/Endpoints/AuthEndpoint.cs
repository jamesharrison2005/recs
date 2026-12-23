using System.Net.Mail;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Recs.Api.Contracts;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;

namespace Recs.Api.Endpoints;

public static partial class AuthEndpoint
{
    private const int MinPasswordLength = 8;
    private const int MaxPasswordLength = 128;

    [GeneratedRegex(@"^[a-zA-Z0-9._-]{2,64}$")]
    private static partial Regex UsernamePattern();

    public static IEndpointRouteBuilder MapAuth(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/auth/register", async (
            RegisterRequest request,
            HttpContext httpContext,
            IUserRepository userRepo,
            IUnitOfWork unitOfWork,
            IPasswordHasher passwordHasher,
            AuthOptions authOptions,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Username))
                return Results.BadRequest(new { error = "username is required." });

            var username = request.Username.Trim();
            if (!UsernamePattern().IsMatch(username))
                return Results.BadRequest(new { error = "username must be 2–64 characters and contain only letters, numbers, '.', '_' or '-'." });

            var normalizedEmail = User.NormalizeEmail(request.Email);
            if (normalizedEmail is null || !IsValidEmail(normalizedEmail))
                return Results.BadRequest(new { error = "A valid email address is required." });

            if (string.IsNullOrEmpty(request.Password) || request.Password.Length < MinPasswordLength || request.Password.Length > MaxPasswordLength)
                return Results.BadRequest(new { error = $"password must be between {MinPasswordLength} and {MaxPasswordLength} characters." });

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

            var role = UserRole.Member;
            if (!string.IsNullOrWhiteSpace(request.OrganiserCode))
            {
                if (string.IsNullOrWhiteSpace(authOptions.OrganiserInviteCode) ||
                    !AuthHelpers.ConstantTimeEquals(authOptions.OrganiserInviteCode.Trim(), request.OrganiserCode.Trim()))
                {
                    return Results.BadRequest(new { error = "Invalid organiser invite code." });
                }
                role = UserRole.Organiser;
            }

            if (await userRepo.GetByEmailAsync(normalizedEmail, ct) is not null)
                return Results.Conflict(new { error = "An account with this email already exists." });

            if (await userRepo.GetByUsernameAsync(username, ct) is not null)
                return Results.Conflict(new { error = "That username is already taken." });

            var userId = $"usr-{Guid.NewGuid().ToString("N")[..12]}";
            var passwordHash = passwordHasher.HashPassword(request.Password);
            var user = new User(
                id: userId,
                username: username,
                homeLocation: homeLocation,
                createdAt: timeProvider.GetUtcNow(),
                email: normalizedEmail,
                passwordHash: passwordHash,
                role: role);

            await userRepo.AddAsync(user, ct);
            await unitOfWork.SaveChangesAsync(ct);

            await SignInAsync(httpContext, user, authOptions);

            return Results.Created("/auth/me", AuthUserResponse.FromDomain(user));
        })
        .WithName("Register");

        routes.MapPost("/auth/login", async (
            LoginRequest request,
            HttpContext httpContext,
            IUserRepository userRepo,
            IPasswordHasher passwordHasher,
            AuthOptions authOptions,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Identifier) || string.IsNullOrEmpty(request.Password))
                return Results.BadRequest(new { error = "identifier and password are required." });

            var identifier = request.Identifier.Trim();
            User? user = identifier.Contains('@')
                ? await userRepo.GetByEmailAsync(identifier, ct)
                : await userRepo.GetByUsernameAsync(identifier, ct);

            user ??= identifier.Contains('@')
                ? await userRepo.GetByUsernameAsync(identifier, ct)
                : await userRepo.GetByEmailAsync(identifier, ct);

            if (user is null || !user.HasPassword || !passwordHasher.VerifyPassword(request.Password, user.PasswordHash!))
            {
                return Results.Json(
                    new { error = "Invalid credentials." },
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            await SignInAsync(httpContext, user, authOptions);

            return Results.Ok(AuthUserResponse.FromDomain(user));
        })
        .WithName("Login");

        routes.MapPost("/auth/logout", async (HttpContext httpContext) =>
        {
            await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Ok(new { signedOut = true });
        })
        .WithName("Logout");

        routes.MapGet("/auth/me", async (
            HttpContext httpContext,
            IUserRepository userRepo,
            CancellationToken ct) =>
        {
            var userId = AuthHelpers.GetAuthenticatedUserId(httpContext.User);
            if (string.IsNullOrWhiteSpace(userId))
            {
                return Results.Json(
                    new { error = "Authentication required." },
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            var user = await userRepo.GetByIdAsync(userId, ct);
            if (user is null)
            {
                await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return Results.Json(
                    new { error = "Session user no longer exists." },
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            return Results.Ok(AuthUserResponse.FromDomain(user));
        })
        .RequireAuthorization()
        .WithName("GetCurrentUser");

        routes.MapPost("/auth/change-password", async (
            ChangePasswordRequest request,
            HttpContext httpContext,
            IUserRepository userRepo,
            IUnitOfWork unitOfWork,
            IPasswordHasher passwordHasher,
            CancellationToken ct) =>
        {
            var userId = AuthHelpers.GetAuthenticatedUserId(httpContext.User);
            if (string.IsNullOrWhiteSpace(userId))
                return Results.Json(new { error = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);

            if (string.IsNullOrEmpty(request.CurrentPassword))
                return Results.BadRequest(new { error = "currentPassword is required." });

            if (string.IsNullOrEmpty(request.NewPassword) || request.NewPassword.Length < MinPasswordLength || request.NewPassword.Length > MaxPasswordLength)
                return Results.BadRequest(new { error = $"newPassword must be between {MinPasswordLength} and {MaxPasswordLength} characters." });

            var user = await userRepo.GetByIdAsync(userId, ct);
            if (user is null || !user.HasPassword || !passwordHasher.VerifyPassword(request.CurrentPassword, user.PasswordHash!))
            {
                return Results.Json(
                    new { error = "Current password is incorrect." },
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            user.UpdatePasswordHash(passwordHasher.HashPassword(request.NewPassword));
            await userRepo.UpdateAsync(user, ct);
            await unitOfWork.SaveChangesAsync(ct);

            return Results.Ok(new { updated = true });
        })
        .RequireAuthorization()
        .WithName("ChangePassword");

        routes.MapPatch("/auth/users/{userId}/role", async (
            string userId,
            UpdateUserRoleRequest request,
            IUserRepository userRepo,
            IUnitOfWork unitOfWork,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(userId))
                return Results.BadRequest(new { error = "userId is required." });

            if (string.IsNullOrWhiteSpace(request.Role) ||
                !Enum.TryParse<UserRole>(request.Role.Trim(), ignoreCase: true, out var role))
            {
                return Results.BadRequest(new
                {
                    error = $"Invalid role '{request.Role}'. Valid values: {string.Join(", ", Enum.GetNames<UserRole>())}."
                });
            }

            var user = await userRepo.GetByIdAsync(userId.Trim(), ct);
            if (user is null)
                return Results.NotFound(new { error = $"User '{userId}' was not found." });

            user.SetRole(role);
            await userRepo.UpdateAsync(user, ct);
            await unitOfWork.SaveChangesAsync(ct);

            return Results.Ok(AuthUserResponse.FromDomain(user));
        })
        .RequireAuthorization("AdminOnly")
        .WithName("UpdateUserRole");

        return routes;
    }

    private static Task SignInAsync(HttpContext httpContext, User user, AuthOptions authOptions)
    {
        var sessionDays = authOptions.SessionDays > 0 ? authOptions.SessionDays : 14;
        var properties = new AuthenticationProperties
        {
            IsPersistent = true,
            AllowRefresh = true,
            ExpiresUtc = DateTimeOffset.UtcNow.AddDays(sessionDays)
        };

        return httpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            AuthHelpers.BuildPrincipal(user),
            properties);
    }

    private static bool IsValidEmail(string email)
    {
        if (email.Length > 256 || !email.Contains('@'))
            return false;

        try
        {
            var address = new MailAddress(email);
            var atIndex = address.Address.IndexOf('@');
            return string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase) &&
                   atIndex > 0 &&
                   address.Address.IndexOf('.', atIndex) > atIndex + 1;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
