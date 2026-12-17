using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Recs.Domain.Enums;
using Recs.Infrastructure.Persistence;

namespace Recs.Seeder.Iom;

public sealed class EventLivenessReport
{
    [JsonPropertyName("checkedAt")]
    public DateTimeOffset CheckedAt { get; init; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("checkedCount")]
    public int CheckedCount { get; init; }

    [JsonPropertyName("confirmedLiveCount")]
    public int ConfirmedLiveCount { get; init; }

    [JsonPropertyName("unverifiedCount")]
    public int UnverifiedCount { get; init; }

    [JsonPropertyName("flaggedCancelledCount")]
    public int FlaggedCancelledCount { get; init; }

    [JsonPropertyName("flaggedEvents")]
    public List<EventLivenessEntry> FlaggedEvents { get; init; } = new();
}

public sealed class EventLivenessEntry
{
    [JsonPropertyName("itemId")]
    public string ItemId { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; init; } = string.Empty;
}

/// <summary>
/// Deep-verifies near-term upcoming event URLs to detect 404/410 removals or
/// cancellation notices on the target page (e.g. "event has been cancelled").
/// </summary>
public sealed class EventLivenessVerifier
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private static readonly string[] CancellationBodySignals =
    [
        "event has been cancelled",
        "event has been canceled",
        "this event is cancelled",
        "this event is canceled",
        "event cancelled",
        "event postponed",
        "has been postponed",
        "no longer taking place",
        "this event is no longer available"
    ];

    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly int _maxConcurrency;

    public EventLivenessVerifier(HttpClient httpClient, TimeProvider? timeProvider = null, int maxConcurrency = 4)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _maxConcurrency = Math.Clamp(maxConcurrency, 1, 10);
    }

    public async Task<EventLivenessReport> VerifyUpcomingEventsAsync(
        IEnumerable<IomCatalogDocument> documents,
        int horizonDays = 14,
        RecsDbContext? dbContext = null,
        string? outputPath = null,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var cutoff = now.AddDays(Math.Max(1, horizonDays));

        var targets = documents
            .SelectMany(doc => doc.Items
                .Where(item =>
                    item.IsActive &&
                    string.Equals(item.Type, nameof(ItemType.Event), StringComparison.OrdinalIgnoreCase) &&
                    item.EventStart.HasValue &&
                    item.EventStart.Value <= cutoff &&
                    (item.EventEnd ?? item.EventStart.Value.AddHours(6)) >= now &&
                    TryParseHttpUri(item.SourceUrl))
                .Select(item => (ItemId: IomItemMapper.ToItemId(doc.Source, item.ExternalId), Item: item)))
            .GroupBy(t => t.ItemId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        var flagged = new List<EventLivenessEntry>();
        var liveIds = new List<string>();
        int unverified = 0;
        var gate = new object();

        using var semaphore = new SemaphoreSlim(_maxConcurrency);
        var tasks = targets.Select(async target =>
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var outcome = await ProbeEventPageAsync(target.Item.SourceUrl!.Trim(), cancellationToken);
                lock (gate)
                {
                    if (outcome.State == EventProbeState.Live)
                    {
                        liveIds.Add(target.ItemId);
                    }
                    else if (outcome.State == EventProbeState.Unverified)
                    {
                        unverified++;
                    }
                    else
                    {
                        flagged.Add(new EventLivenessEntry
                        {
                            ItemId = target.ItemId,
                            Name = target.Item.Name,
                            Url = target.Item.SourceUrl!.Trim(),
                            Reason = outcome.Reason
                        });
                    }
                }
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);

        if (dbContext is not null)
        {
            var touchedIds = liveIds.Concat(flagged.Select(f => f.ItemId)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (touchedIds.Count > 0)
            {
                var dbItems = await dbContext.Items
                    .Where(i => touchedIds.Contains(i.Id))
                    .ToDictionaryAsync(i => i.Id, StringComparer.OrdinalIgnoreCase, cancellationToken);

                foreach (var id in liveIds)
                {
                    if (dbItems.TryGetValue(id, out var item))
                    {
                        var bumped = Math.Min(1.0f, Math.Max(item.ConfidenceScore, 0.85f));
                        item.UpdateVerification(item.VerificationStatus, bumped, item.SourceName, now);
                    }
                }

                foreach (var bad in flagged)
                {
                    if (dbItems.TryGetValue(bad.ItemId, out var item))
                    {
                        item.UpdateStatus(false);
                        item.UpdateVerification(VerificationStatus.FlaggedIssue, 0.1f, item.SourceName, now);
                    }
                }

                await dbContext.SaveChangesAsync(cancellationToken);
            }
        }

        var report = new EventLivenessReport
        {
            CheckedAt = now,
            CheckedCount = targets.Count,
            ConfirmedLiveCount = liveIds.Count,
            UnverifiedCount = unverified,
            FlaggedCancelledCount = flagged.Count,
            FlaggedEvents = flagged.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList()
        };

        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(report, WriteOptions), cancellationToken);
        }

        return report;
    }

    private async Task<EventProbeOutcome> ProbeEventPageAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync(url, cancellationToken);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                return new EventProbeOutcome(EventProbeState.Flagged, $"HTTP {(int)response.StatusCode} ({response.StatusCode})");

            if (!response.IsSuccessStatusCode)
                return new EventProbeOutcome(EventProbeState.Unverified, $"HTTP {(int)response.StatusCode}");

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var lower = body.ToLowerInvariant();
            foreach (var signal in CancellationBodySignals)
            {
                if (lower.Contains(signal, StringComparison.Ordinal))
                    return new EventProbeOutcome(EventProbeState.Flagged, $"Page contains cancellation notice: '{signal}'");
            }

            return new EventProbeOutcome(EventProbeState.Live, "OK");
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError)
        {
            return new EventProbeOutcome(EventProbeState.Flagged, $"Unreachable host: {ex.Message}");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return new EventProbeOutcome(EventProbeState.Unverified, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static bool TryParseHttpUri(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) &&
        Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
         uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

    private enum EventProbeState { Live, Unverified, Flagged }
    private readonly record struct EventProbeOutcome(EventProbeState State, string Reason);
}
