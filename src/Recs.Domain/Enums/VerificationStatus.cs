namespace Recs.Domain.Enums;

/// <summary>
/// Provenance and verification confidence level for a catalog item.
/// </summary>
public enum VerificationStatus
{
    Unverified = 0,
    ScheduledRecurring = 1,
    OfficialListing = 2,
    ConfirmedTicketed = 3,
    VerifiedOrganiser = 4,
    FlaggedIssue = 5
}
