using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recs.Domain.Enums;
using Recs.Infrastructure.Persistence;

namespace Recs.Seeder.Iom;

public sealed class IomImportSummary
{
    public int FilesProcessed { get; set; }
    public int Inserted { get; set; }
    public int Updated { get; set; }
    public int Skipped { get; set; }
    public int Pruned { get; set; }
    public int OverridesApplied { get; set; }
    public int Deactivated { get; set; }
    public Dictionary<string, int> SkipReasons { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void RecordSkip(string reason)
    {
        Skipped++;
        SkipReasons[reason] = SkipReasons.GetValueOrDefault(reason) + 1;
    }

    public string Render()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Isle of Man JSON Import Summary ===");
        sb.AppendLine($"Files processed: {FilesProcessed}");
        sb.AppendLine($"Inserted:        {Inserted}");
        sb.AppendLine($"Updated:         {Updated}");
        sb.AppendLine($"Skipped:         {Skipped}");
        if (Pruned > 0)
        {
            sb.AppendLine($"Pruned missing:  {Pruned}");
        }
        if (OverridesApplied > 0 || Deactivated > 0)
        {
            sb.AppendLine($"Overrides:       {OverridesApplied} ({Deactivated} deactivated)");
        }

        if (SkipReasons.Count > 0)
        {
            sb.AppendLine("Skip reasons:");
            foreach (var (reason, count) in SkipReasons.OrderByDescending(kv => kv.Value))
            {
                sb.AppendLine($"  - {reason}: {count}");
            }
        }

        return sb.ToString().TrimEnd();
    }
}

public sealed class IomJsonDataLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly RecsDbContext _context;
    private readonly TimeProvider _timeProvider;

    public IomJsonDataLoader(RecsDbContext context, TimeProvider? timeProvider = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IomImportSummary> ImportFilesAsync(
        IEnumerable<string> catalogFilePaths,
        IEnumerable<string>? recurringFilePaths = null,
        int horizonDays = 30,
        CancellationToken cancellationToken = default,
        IEnumerable<string>? overrideFilePaths = null)
    {
        await _context.Database.MigrateAsync(cancellationToken);

        var summary = new IomImportSummary();
        var existingById = await _context.Items
            .ToDictionaryAsync(i => i.Id, StringComparer.OrdinalIgnoreCase, cancellationToken);

        var now = _timeProvider.GetUtcNow();

        foreach (var path in catalogFilePaths)
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken);
            var doc = JsonSerializer.Deserialize<IomCatalogDocument>(json, JsonOptions);
            if (doc is null)
                continue;

            summary.FilesProcessed++;
            var seenIds = UpsertItems(doc.Source, doc.Items, existingById, summary, doc.GeneratedAt ?? now);

            // Disappearance pruning: if a previously imported future event disappears from a fresh
            // live collection, curated file, Strava club sync, or Facebook Page sync, automatically deactivate it.
            if (doc.Source.Equals("iom-collected", StringComparison.OrdinalIgnoreCase) ||
                doc.Source.Equals("iom-curated", StringComparison.OrdinalIgnoreCase) ||
                doc.Source.Equals("iom-strava", StringComparison.OrdinalIgnoreCase) ||
                doc.Source.Equals("iom-facebook", StringComparison.OrdinalIgnoreCase))
            {
                var sourcePrefix = IomItemMapper.ToSourcePrefix(doc.Source);
                foreach (var existing in existingById.Values)
                {
                    if (!existing.IsActive || existing.Type != ItemType.Event)
                        continue;

                    if (!existing.Id.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (seenIds.Contains(existing.Id))
                        continue;

                    var effectiveEnd = existing.EventEnd ?? existing.EventStart;
                    if (effectiveEnd.HasValue && effectiveEnd.Value < now)
                        continue;

                    existing.UpdateStatus(false);
                    existing.UpdateVerification(VerificationStatus.FlaggedIssue, 0.1f, existing.SourceName, now);
                    summary.Pruned++;
                }
            }
        }

        if (recurringFilePaths is not null)
        {
            foreach (var path in recurringFilePaths)
            {
                var json = await File.ReadAllTextAsync(path, cancellationToken);
                var doc = JsonSerializer.Deserialize<IomRecurringDocument>(json, JsonOptions);
                if (doc is null)
                    continue;

                summary.FilesProcessed++;
                var expanded = IomItemMapper.ExpandRecurring(doc, now, horizonDays);
                UpsertItems(doc.Source, expanded, existingById, summary, now);
            }
        }

        if (overrideFilePaths is not null)
        {
            foreach (var path in overrideFilePaths)
            {
                var json = await File.ReadAllTextAsync(path, cancellationToken);
                var doc = JsonSerializer.Deserialize<IomVenueOverridesDocument>(json, JsonOptions);
                if (doc is null)
                    continue;

                summary.FilesProcessed++;
                var result = IomVenueOverrideApplier.Apply(doc, existingById);
                summary.OverridesApplied += result.MatchedItems;
                summary.Deactivated += result.DeactivatedItems;
            }
        }

        await _context.SaveChangesAsync(cancellationToken);
        return summary;
    }

    private HashSet<string> UpsertItems(
        string source,
        IEnumerable<IomCatalogItem> rawItems,
        Dictionary<string, Domain.Entities.Item> existingById,
        IomImportSummary summary,
        DateTimeOffset verifiedAt)
    {
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in rawItems)
        {
            var mapped = IomItemMapper.Map(source, raw);
            if (mapped.Item is null)
            {
                summary.RecordSkip(mapped.SkipReason ?? "Unknown");
                continue;
            }

            seenIds.Add(mapped.Item.Id);

            if (existingById.TryGetValue(mapped.Item.Id, out var existing))
            {
                // Preserve prior manual closures/flags unless explicitly reopened by an override.
                var keepActive = existing.IsActive && mapped.Item.IsActive;
                existing.UpdateDetails(
                    name: mapped.Item.Name,
                    category: mapped.Item.Category,
                    priceTier: mapped.Item.PriceTier,
                    location: mapped.Item.Location,
                    tags: mapped.Item.Tags,
                    description: mapped.Item.Description,
                    eventStart: mapped.Item.EventStart,
                    eventEnd: mapped.Item.EventEnd,
                    isActive: keepActive,
                    type: mapped.Item.Type);

                if (existing.VerificationStatus != VerificationStatus.FlaggedIssue &&
                    existing.VerificationStatus != VerificationStatus.VerifiedOrganiser)
                {
                    existing.UpdateVerification(
                        mapped.Item.VerificationStatus,
                        mapped.Item.ConfidenceScore,
                        mapped.Item.SourceName,
                        mapped.Item.LastVerifiedAt ?? verifiedAt);
                }

                summary.Updated++;
            }
            else
            {
                if (!mapped.Item.LastVerifiedAt.HasValue)
                {
                    mapped.Item.UpdateVerification(
                        mapped.Item.VerificationStatus,
                        mapped.Item.ConfidenceScore,
                        mapped.Item.SourceName,
                        verifiedAt);
                }

                _context.Items.Add(mapped.Item);
                existingById[mapped.Item.Id] = mapped.Item;
                summary.Inserted++;
            }
        }

        return seenIds;
    }
}
