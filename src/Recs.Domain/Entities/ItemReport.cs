using Recs.Domain.Enums;

namespace Recs.Domain.Entities;

/// <summary>
/// User or organiser feedback record confirming or flagging a venue, activity, or event.
/// </summary>
public class ItemReport
{
    public string Id { get; private set; }
    public string ItemId { get; private set; }
    public ItemReportType ReportType { get; private set; }
    public string UserId { get; private set; }
    public string? Comment { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private ItemReport()
    {
        Id = null!;
        ItemId = null!;
        UserId = null!;
    }

    public ItemReport(
        string id,
        string itemId,
        ItemReportType reportType,
        string? userId = null,
        string? comment = null,
        DateTimeOffset? createdAt = null)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Report ID cannot be null or whitespace.", nameof(id));

        if (string.IsNullOrWhiteSpace(itemId))
            throw new ArgumentException("Item ID cannot be null or whitespace.", nameof(itemId));

        Id = id.Trim();
        ItemId = itemId.Trim();
        ReportType = reportType;
        UserId = string.IsNullOrWhiteSpace(userId) ? "anonymous" : userId.Trim();
        Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
    }
}
