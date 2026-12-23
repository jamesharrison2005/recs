using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.Cookies;
using Recs.Application.Models;
using Recs.Domain.Entities;
using Recs.Domain.Enums;

namespace Recs.Api.Endpoints;

internal static class AuthHelpers
{
    public static ClaimsPrincipal BuildPrincipal(User user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, user.Role.ToString())
        };

        if (!string.IsNullOrWhiteSpace(user.Email))
        {
            claims.Add(new Claim(ClaimTypes.Email, user.Email));
        }

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }

    public static string? GetAuthenticatedUserId(ClaimsPrincipal? principal) =>
        principal?.Identity?.IsAuthenticated == true
            ? principal.FindFirstValue(ClaimTypes.NameIdentifier)
            : null;

    public static string? GetAuthenticatedUsername(ClaimsPrincipal? principal) =>
        principal?.Identity?.IsAuthenticated == true
            ? principal.FindFirstValue(ClaimTypes.Name)
            : null;

    public static bool IsAdmin(ClaimsPrincipal? principal) =>
        principal?.Identity?.IsAuthenticated == true &&
        principal.IsInRole(nameof(UserRole.Admin));

    public static bool IsOrganiserOrAdmin(ClaimsPrincipal? principal) =>
        principal?.Identity?.IsAuthenticated == true &&
        (principal.IsInRole(nameof(UserRole.Organiser)) || principal.IsInRole(nameof(UserRole.Admin)));

    /// <summary>
    /// Enforces ownership on password-protected accounts (always) and on all accounts
    /// when <see cref="AuthOptions.RequireAuthForMutations"/> is enabled.
    /// </summary>
    public static IResult? CheckAccountMutationAccess(
        ClaimsPrincipal? principal,
        User? targetUser,
        string targetUserId,
        AuthOptions authOptions)
    {
        var requiresAuth = authOptions.RequireAuthForMutations || targetUser is { HasPassword: true };
        if (!requiresAuth)
        {
            return null;
        }

        var currentUserId = GetAuthenticatedUserId(principal);
        if (string.IsNullOrWhiteSpace(currentUserId))
        {
            return Results.Json(
                new { error = "Authentication required to modify this account." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        if (!string.Equals(currentUserId, targetUserId, StringComparison.OrdinalIgnoreCase) &&
            !IsAdmin(principal))
        {
            return Results.Json(
                new { error = "You can only modify your own account." },
                statusCode: StatusCodes.Status403Forbidden);
        }

        return null;
    }

    /// <summary>
    /// Enforces Organiser/Admin role when <see cref="AuthOptions.RequireAuthForMutations"/> is enabled,
    /// or optionally whenever a signed-in Member attempts a moderation action.
    /// </summary>
    public static IResult? CheckOrganiserAccess(
        ClaimsPrincipal? principal,
        AuthOptions authOptions,
        bool blockSignedInMember = false)
    {
        if (authOptions.RequireAuthForMutations)
        {
            if (principal?.Identity?.IsAuthenticated != true)
            {
                return Results.Json(
                    new { error = "Authentication required." },
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            if (!IsOrganiserOrAdmin(principal))
            {
                return Results.Json(
                    new { error = "Organiser or Admin role is required for this action." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            return null;
        }

        if (blockSignedInMember &&
            principal?.Identity?.IsAuthenticated == true &&
            !IsOrganiserOrAdmin(principal))
        {
            return Results.Json(
                new { error = "Organiser or Admin role is required for this action." },
                statusCode: StatusCodes.Status403Forbidden);
        }

        return null;
    }

    public static bool ConstantTimeEquals(string expected, string actual)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var actualBytes = Encoding.UTF8.GetBytes(actual);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }
}
