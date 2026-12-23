namespace Recs.Application.Models;

public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>
    /// When true, mutating endpoints (/rate, /users/{id}/preferences, /events, /events/import-ical, /items/{id}/status)
    /// require an authenticated cookie session (and Organiser/Admin role for organiser actions).
    /// When false, legacy/demo users without passwords remain accessible for local exploration while
    /// password-protected accounts still require ownership authentication.
    /// </summary>
    public bool RequireAuthForMutations { get; set; }

    /// <summary>
    /// Optional shared invite code that grants the Organiser role on self-registration.
    /// Leave blank to require an Admin to promote users to Organiser.
    /// </summary>
    public string? OrganiserInviteCode { get; set; }

    /// <summary>
    /// Sliding cookie lifetime in days.
    /// </summary>
    public int SessionDays { get; set; } = 14;
}
