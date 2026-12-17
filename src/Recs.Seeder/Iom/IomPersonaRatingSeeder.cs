using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Recs.Domain.Entities;
using Recs.Domain.Enums;
using Recs.Domain.ValueObjects;
using Recs.Infrastructure.Persistence;

namespace Recs.Seeder.Iom;

public sealed class IomPersonaSeedSummary
{
    public int UsersInserted { get; set; }
    public int UsersExisting { get; set; }
    public int RatingsInserted { get; set; }
    public int RatingsSkipped { get; set; }
    public int ActiveCatalogItems { get; set; }

    public string Render()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Isle of Man Starter Persona & Ratings Seed Summary ===");
        sb.AppendLine($"Active catalog items: {ActiveCatalogItems:N0}");
        sb.AppendLine($"Users inserted:       {UsersInserted:N0} ({UsersExisting:N0} already existed)");
        sb.AppendLine($"Ratings inserted:     {RatingsInserted:N0} ({RatingsSkipped:N0} already existed)");
        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// Deterministically seeds realistic Isle of Man user personas and preference-aligned ratings
/// across real active catalog items in <c>recs-iom.db</c> so Matrix Factorization (<c>Recs.Trainer</c>)
/// can learn collaborative latent factors and activate Hybrid recommendations on Isle of Man data.
/// Safe to re-run: never duplicates seeded ratings or modifies real users' ratings.
/// </summary>
public sealed class IomPersonaRatingSeeder
{
    private sealed record PersonaArchetype(
        string Key,
        string DisplayPrefix,
        string[] PreferredCategories,
        string[] PreferredTags,
        string[] DislikedCategories,
        PriceTier[] PreferredPriceTiers,
        double MaxDistanceKm,
        (string Town, double Lat, double Lon)[] HomeTowns);

    private static readonly PersonaArchetype[] Archetypes =
    [
        new(
            Key: "cyclist",
            DisplayPrefix: "IoM Cyclist",
            PreferredCategories: ["Cycling", "Sports", "Outdoor & Walking", "Cafe", "Climbing"],
            PreferredTags: ["cycling", "mtb", "gravel", "road-cycling", "sports", "cafe", "outdoor", "running"],
            DislikedCategories: ["Fast Food", "Cinema", "Bar"],
            PreferredPriceTiers: [PriceTier.Free, PriceTier.Budget, PriceTier.Moderate],
            MaxDistanceKm: 25.0,
            HomeTowns: [("Douglas", 54.1523, -4.4861), ("Onchan", 54.1731, -4.4517), ("Foxdale", 54.1656, -4.6350), ("Peel", 54.2219, -4.6910)]),

        new(
            Key: "foodie",
            DisplayPrefix: "IoM Foodie",
            PreferredCategories: ["Seafood", "Restaurant", "Pub", "Cafe", "British", "Italian", "Market"],
            PreferredTags: ["seafood", "pub", "restaurant", "local-produce", "british", "italian", "coffee"],
            DislikedCategories: ["Fast Food", "Sports & Fitness", "Climbing"],
            PreferredPriceTiers: [PriceTier.Moderate, PriceTier.Expensive],
            MaxDistanceKm: 18.0,
            HomeTowns: [("Douglas", 54.1523, -4.4861), ("Peel", 54.2219, -4.6910), ("Castletown", 54.0744, -4.6536), ("Ramsey", 54.3227, -4.3853)]),

        new(
            Key: "culture",
            DisplayPrefix: "IoM Culture Fan",
            PreferredCategories: ["Arts & Culture", "Heritage & Museums", "Live Music", "Cinema", "Comedy", "Cafe"],
            PreferredTags: ["arts", "heritage", "live-music", "cinema", "comedy", "indoor", "community"],
            DislikedCategories: ["Fast Food", "Golf", "Watersports"],
            PreferredPriceTiers: [PriceTier.Budget, PriceTier.Moderate],
            MaxDistanceKm: 20.0,
            HomeTowns: [("Douglas", 54.1523, -4.4861), ("Port Erin", 54.0849, -4.7574), ("Peel", 54.2219, -4.6910), ("Castletown", 54.0744, -4.6536)]),

        new(
            Key: "outdoors",
            DisplayPrefix: "IoM Outdoor Explorer",
            PreferredCategories: ["Outdoor & Walking", "Watersports", "Cycling", "Swimming", "Climbing", "Pub"],
            PreferredTags: ["walking", "hiking", "watersports", "coastal", "outdoor", "swimming", "scenic", "pub"],
            DislikedCategories: ["Fast Food", "Cinema", "Bar"],
            PreferredPriceTiers: [PriceTier.Free, PriceTier.Budget, PriceTier.Moderate],
            MaxDistanceKm: 30.0,
            HomeTowns: [("Peel", 54.2219, -4.6910), ("Port Erin", 54.0849, -4.7574), ("Laxey", 54.2300, -4.4008), ("Ramsey", 54.3227, -4.3853)]),

        new(
            Key: "family",
            DisplayPrefix: "IoM Family Explorer",
            PreferredCategories: ["Family & Kids", "Attractions", "Heritage & Museums", "Swimming", "Cafe", "Cinema", "Market"],
            PreferredTags: ["family-friendly", "heritage", "swimming", "cinema", "cafe", "walking", "free-entry"],
            DislikedCategories: ["Bar", "Pub"],
            PreferredPriceTiers: [PriceTier.Free, PriceTier.Budget, PriceTier.Moderate],
            MaxDistanceKm: 22.0,
            HomeTowns: [("Douglas", 54.1523, -4.4861), ("Onchan", 54.1731, -4.4517), ("Ramsey", 54.3227, -4.3853), ("Castletown", 54.0744, -4.6536)]),

        new(
            Key: "nightlife",
            DisplayPrefix: "IoM Music & Pubs",
            PreferredCategories: ["Pub", "Bar", "Live Music", "Comedy", "Sports", "Pizza", "Seafood"],
            PreferredTags: ["pub", "bar", "live-music", "evening", "comedy", "spectator", "football"],
            DislikedCategories: ["Golf", "Heritage & Museums", "Family & Kids"],
            PreferredPriceTiers: [PriceTier.Budget, PriceTier.Moderate],
            MaxDistanceKm: 15.0,
            HomeTowns: [("Douglas", 54.1523, -4.4861), ("Peel", 54.2219, -4.6910), ("Ramsey", 54.3227, -4.3853)])
    ];

    private readonly RecsDbContext _context;
    private readonly TimeProvider _timeProvider;

    public IomPersonaRatingSeeder(RecsDbContext context, TimeProvider? timeProvider = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IomPersonaSeedSummary> SeedAsync(
        int usersPerArchetype = 25,
        int ratingsPerUser = 36,
        int randomSeed = 20261217,
        CancellationToken cancellationToken = default)
    {
        await _context.Database.MigrateAsync(cancellationToken);

        usersPerArchetype = Math.Clamp(usersPerArchetype, 2, 100);
        ratingsPerUser = Math.Clamp(ratingsPerUser, 8, 80);

        var activeItems = await _context.Items
            .AsNoTracking()
            .Where(i => i.IsActive)
            .OrderBy(i => i.Id)
            .ToListAsync(cancellationToken);

        var summary = new IomPersonaSeedSummary
        {
            ActiveCatalogItems = activeItems.Count
        };

        if (activeItems.Count == 0)
            return summary;

        var existingUserIds = (await _context.Users
            .AsNoTracking()
            .Select(u => u.Id)
            .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existingRatingPairs = (await _context.Ratings
            .AsNoTracking()
            .Select(r => new { r.UserId, r.ItemId })
            .ToListAsync(cancellationToken))
            .Select(r => $"{r.UserId}|{r.ItemId}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var baseTimestamp = _timeProvider.GetUtcNow().AddDays(-30);

        foreach (var archetype in Archetypes)
        {
            var likedPool = activeItems
                .Where(item => MatchesArchetypeLikes(item, archetype))
                .ToList();

            var dislikedPool = activeItems
                .Where(item => MatchesArchetypeDislikes(item, archetype))
                .ToList();

            var neutralPool = activeItems
                .Where(item => !MatchesArchetypeLikes(item, archetype) && !MatchesArchetypeDislikes(item, archetype))
                .ToList();

            for (int idx = 1; idx <= usersPerArchetype; idx++)
            {
                var userId = $"iom-{archetype.Key}-{idx:D2}";
                var userRng = new Random(HashSeed(randomSeed, userId));
                var home = archetype.HomeTowns[(idx - 1) % archetype.HomeTowns.Length];
                var homeLocation = new GeoLocation(home.Lat, home.Lon);
                var createdOffsetDays = userRng.Next(0, 10);

                if (existingUserIds.Add(userId))
                {
                    var prefs = new UserPreferences(
                        preferredCategories: archetype.PreferredCategories,
                        preferredTags: archetype.PreferredTags,
                        preferredPriceTiers: archetype.PreferredPriceTiers,
                        maxTravelDistanceKm: archetype.MaxDistanceKm);

                    var user = new User(
                        id: userId,
                        username: $"{archetype.DisplayPrefix} {idx:D2} ({home.Town})",
                        homeLocation: homeLocation,
                        preferences: prefs,
                        createdAt: baseTimestamp.AddDays(createdOffsetDays));

                    _context.Users.Add(user);
                    summary.UsersInserted++;
                }
                else
                {
                    summary.UsersExisting++;
                }

                // Sample ~60% liked, ~20% neutral, ~20% disliked items with slight preference for items near home town
                // so collaborative matrix factorization learns clean cluster + local patterns while keeping unseen items.
                int targetLiked = (int)Math.Round(ratingsPerUser * 0.60);
                int targetDisliked = (int)Math.Round(ratingsPerUser * 0.20);
                int targetNeutral = Math.Max(0, ratingsPerUser - targetLiked - targetDisliked);

                var selected = new List<(Item Item, float BaseScore)>(ratingsPerUser);
                var chosenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                float userBias = (float)(userRng.NextDouble() * 0.4 - 0.2);

                AddSampledItems(selected, chosenIds, likedPool, homeLocation, targetLiked, 4.45f, 0.55f, userBias, userRng);
                AddSampledItems(selected, chosenIds, dislikedPool, homeLocation, targetDisliked, 1.65f, 0.55f, userBias, userRng);
                AddSampledItems(selected, chosenIds, neutralPool, homeLocation, targetNeutral, 3.15f, 0.65f, userBias, userRng);

                foreach (var (item, score) in selected)
                {
                    var ratingOffsetHours = userRng.Next(1, 700);
                    var pairKey = $"{userId}|{item.Id}";
                    if (!existingRatingPairs.Add(pairKey))
                    {
                        summary.RatingsSkipped++;
                        continue;
                    }

                    var ratingId = BuildDeterministicRatingId(userId, item.Id);
                    var rating = new Rating(
                        id: ratingId,
                        userId: userId,
                        itemId: item.Id,
                        score: score,
                        timestamp: baseTimestamp.AddHours(ratingOffsetHours));

                    _context.Ratings.Add(rating);
                    summary.RatingsInserted++;
                }
            }
        }

        await _context.SaveChangesAsync(cancellationToken);
        return summary;
    }

    private static bool MatchesArchetypeLikes(Item item, PersonaArchetype archetype)
    {
        if (archetype.PreferredCategories.Any(c => item.Category.Equals(c, StringComparison.OrdinalIgnoreCase)))
            return true;

        int tagHits = archetype.PreferredTags.Count(t => item.Tags.Contains(t));
        return tagHits >= 2;
    }

    private static bool MatchesArchetypeDislikes(Item item, PersonaArchetype archetype) =>
        archetype.DislikedCategories.Any(c => item.Category.Equals(c, StringComparison.OrdinalIgnoreCase));

    private static void AddSampledItems(
        List<(Item Item, float Score)> target,
        HashSet<string> chosenIds,
        List<Item> pool,
        GeoLocation home,
        int count,
        float meanScore,
        float spread,
        float userBias,
        Random rng)
    {
        if (pool.Count == 0 || count <= 0)
            return;

        // Focus sampling on a consistent core subset (top 55% + nearby items) so co-rating density
        // is high enough for Matrix Factorization to learn strong item factors while leaving ~45% unseen.
        var weightedOrder = pool
            .OrderBy(item =>
            {
                var distKm = item.DistanceToKm(home);
                var proximityBonus = distKm <= 8.0 ? 0.6 : distKm <= 20.0 ? 0.85 : 1.15;
                return rng.NextDouble() * proximityBonus;
            })
            .ToList();

        int added = 0;
        foreach (var item in weightedOrder)
        {
            if (added >= count)
                break;

            if (!chosenIds.Add(item.Id))
                continue;

            var raw = meanScore + userBias + (float)((rng.NextDouble() * 2.0 - 1.0) * spread);
            var roundedHalfStar = MathF.Round(Math.Clamp(raw, 1.0f, 5.0f) * 2f) / 2f;
            target.Add((item, roundedHalfStar));
            added++;
        }
    }

    private static int HashSeed(int baseSeed, string userId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{baseSeed}:{userId}"));
        return BitConverter.ToInt32(hash, 0);
    }

    private static string BuildDeterministicRatingId(string userId, string itemId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{userId}|{itemId}"));
        return $"iom-r-{Convert.ToHexString(hash)[..24].ToLowerInvariant()}";
    }
}
