using Recs.Domain.Entities;
using Recs.Domain.Enums;

namespace Recs.Application.Common.Interfaces;

public interface IItemReportRepository
{
    Task AddAsync(ItemReport report, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ItemReport>> GetByItemIdAsync(string itemId, CancellationToken cancellationToken = default);
    Task<int> CountDistinctReportersAsync(
        string itemId,
        IEnumerable<ItemReportType> reportTypes,
        CancellationToken cancellationToken = default);
}
