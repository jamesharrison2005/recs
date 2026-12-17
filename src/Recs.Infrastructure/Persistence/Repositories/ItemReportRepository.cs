using Microsoft.EntityFrameworkCore;
using Recs.Application.Common.Interfaces;
using Recs.Domain.Entities;
using Recs.Domain.Enums;

namespace Recs.Infrastructure.Persistence.Repositories;

public sealed class ItemReportRepository : IItemReportRepository
{
    private readonly RecsDbContext _context;

    public ItemReportRepository(RecsDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(ItemReport report, CancellationToken cancellationToken = default)
    {
        await _context.ItemReports.AddAsync(report, cancellationToken);
    }

    public async Task<IReadOnlyList<ItemReport>> GetByItemIdAsync(string itemId, CancellationToken cancellationToken = default)
    {
        var reports = await _context.ItemReports
            .AsNoTracking()
            .Where(r => r.ItemId == itemId)
            .ToListAsync(cancellationToken);

        return reports
            .OrderByDescending(r => r.CreatedAt)
            .ToList();
    }

    public async Task<int> CountDistinctReportersAsync(
        string itemId,
        IEnumerable<ItemReportType> reportTypes,
        CancellationToken cancellationToken = default)
    {
        var typeSet = reportTypes.ToHashSet();
        if (typeSet.Count == 0)
            return 0;

        var reporters = await _context.ItemReports
            .AsNoTracking()
            .Where(r => r.ItemId == itemId && typeSet.Contains(r.ReportType))
            .Select(r => r.UserId)
            .ToListAsync(cancellationToken);

        return reporters
            .Select(u => u.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
    }
}
