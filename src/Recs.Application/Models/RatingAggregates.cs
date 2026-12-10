namespace Recs.Application.Models;

public sealed record ItemRatingStats(string ItemId, double AverageScore, int ReviewCount);

public sealed record RatingEntry(string UserId, string ItemId, float Score);
