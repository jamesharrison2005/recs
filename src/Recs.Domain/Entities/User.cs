using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;

namespace Recs.Domain.Entities;

public class User
{
    public string Id { get; private set; }
    public string Username { get; private set; }
    public string? Email { get; private set; }
    public string? PasswordHash { get; private set; }
    public UserRole Role { get; private set; }
    public GeoLocation? HomeLocation { get; private set; }
    public UserPreferences Preferences { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public bool HasPassword => !string.IsNullOrWhiteSpace(PasswordHash);

    /// <summary>
    /// Used by EF Core to materialise a <see cref="User"/> from the database,
    /// bypassing the validating constructor. Not for application use.
    /// </summary>
    private User()
    {
        Id = null!;
        Username = null!;
        Preferences = null!;
        Role = UserRole.Member;
    }

    public User(
        string id,
        string username,
        GeoLocation? homeLocation = null,
        UserPreferences? preferences = null,
        DateTimeOffset? createdAt = null,
        string? email = null,
        string? passwordHash = null,
        UserRole role = UserRole.Member)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("User ID cannot be null or whitespace.", nameof(id));
        }

        if (string.IsNullOrWhiteSpace(username))
        {
            throw new ArgumentException("Username cannot be null or whitespace.", nameof(username));
        }

        Id = id.Trim();
        Username = username.Trim();
        Email = NormalizeEmail(email);
        PasswordHash = string.IsNullOrWhiteSpace(passwordHash) ? null : passwordHash.Trim();
        Role = role;
        HomeLocation = homeLocation;
        Preferences = preferences ?? UserPreferences.Empty;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
    }

    public void SetCredentials(string email, string passwordHash)
    {
        var normalized = NormalizeEmail(email);
        if (normalized is null)
        {
            throw new ArgumentException("Email cannot be null or whitespace.", nameof(email));
        }

        if (string.IsNullOrWhiteSpace(passwordHash))
        {
            throw new ArgumentException("Password hash cannot be null or whitespace.", nameof(passwordHash));
        }

        Email = normalized;
        PasswordHash = passwordHash.Trim();
    }

    public void UpdatePasswordHash(string passwordHash)
    {
        if (string.IsNullOrWhiteSpace(passwordHash))
        {
            throw new ArgumentException("Password hash cannot be null or whitespace.", nameof(passwordHash));
        }

        PasswordHash = passwordHash.Trim();
    }

    public void SetRole(UserRole role)
    {
        Role = role;
    }

    public static string? NormalizeEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();

    public void UpdatePreferences(UserPreferences preferences)
    {
        Preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
    }

    public void UpdateLocation(GeoLocation? location)
    {
        HomeLocation = location;
    }
}
