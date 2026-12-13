using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recs.Infrastructure.Persistence;

namespace Recs.Seeder.Iom;

public sealed class IomImportSummary
{
    public int FilesProcessed { get; set; }
    public int Inserted { get; set; }
    public int Updated { get; set; }
    public int Skipped { get; set; }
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

        foreach (var path in catalogFilePaths)
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken);
            var doc = JsonSerializer.Deserialize<IomCatalogDocument>(json, JsonOptions);
            if (doc is null)
                continue;

            summary.FilesProcessed++;
            UpsertItems(doc.Source, doc.Items, existingById, summary);
        }

        if (recurringFilePaths is not null)
        {
            var now = _timeProvider.GetUtcNow();
            foreach (var path in recurringFilePaths)
            {
                var json = await File.ReadAllTextAsync(path, cancellationToken);
                var doc = JsonSerializer.Deserialize<IomRecurringDocument>(json, JsonOptions);
                if (doc is null)
                    continue;

                summary.FilesProcessed++;
                var expanded = IomItemMapper.ExpandRecurring(doc, now, horizonDays);
                UpsertItems(doc.Source, expanded, existingById, summary);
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

    private void UpsertItems(
        string source,
        IEnumerable<IomCatalogItem> rawItems,
        Dictionary<string, Domain.Entities.Item> existingById,
        IomImportSummary summary)
    {
        foreach (var raw in rawItems)
        {
            var mapped = IomItemMapper.Map(source, raw);
            if (mapped.Item is null)
            {
                summary.RecordSkip(mapped.SkipReason ?? "Unknown");
                continue;
            }

            if (existingById.TryGetValue(mapped.Item.Id, out var existing))
            {
                // Preserve prior manual closures (e.g. via UI "Report Closed") unless explicitly reopened by an override.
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
                    isActive: keepActive);

                summary.Updated++;
            }
            else
            {
                _context.Items.Add(mapped.Item);
                existingById[mapped.Item.Id] = mapped.Item;
                summary.Inserted++;
            }
        }
    }
}
