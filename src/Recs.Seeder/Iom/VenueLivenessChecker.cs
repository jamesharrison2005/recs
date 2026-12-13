using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Recs.Seeder.Iom;

public sealed class VenueLivenessReport
{
    [JsonPropertyName("checkedAt")]
    public DateTimeOffset CheckedAt { get; init; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("totalWithUrl")]
    public int TotalWithUrl { get; init; }

    [JsonPropertyName("reachableCount")]
    public int ReachableCount { get; init; }

    [JsonPropertyName("unverifiedCount")]
    public int UnverifiedCount { get; init; }

    [JsonPropertyName("suspectClosedCount")]
    public int SuspectClosedCount { get; init; }

    /// <summary>
    /// Venues whose websites returned 404/410 or failed DNS/connection checks.
    /// Review before copying entries into data/iom/venue-overrides.json.
    /// </summary>
    [JsonPropertyName("suspectClosed")]
    public List<VenueLivenessEntry> SuspectClosed { get; init; } = new();
}

public sealed class VenueLivenessEntry
{
    [JsonPropertyName("itemId")]
    public string ItemId { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("town")]
    public string? Town { get; init; }

    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; init; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; init; } = string.Empty;
}

/// <summary>
/// Checks venue website URLs in Isle of Man catalog files to flag potentially
/// permanently closed venues (404/410, expired DNS, refused connections) for human review.
/// Transient errors (403 bot blocks, 429, 5xx, timeouts) are treated as unverified rather than closed.
/// </summary>
public sealed class VenueLivenessChecker
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true
    };

    private readonly HttpClient _httpClient;
    private readonly int _maxConcurrency;

    public VenueLivenessChecker(HttpClient httpClient, int maxConcurrency = 6)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _maxConcurrency = Math.Clamp(maxConcurrency, 1, 16);
    }

    public async Task<VenueLivenessReport> CheckCatalogAsync(
        IEnumerable<IomCatalogDocument> documents,
        string? outputPath = null,
        CancellationToken cancellationToken = default)
    {
        var targets = documents
            .SelectMany(doc => doc.Items
                .Where(item => item.IsActive && TryParseHttpUri(item.SourceUrl, out _))
                .Select(item => (Source: doc.Source, Item: item)))
            .ToList();

        var suspect = new List<VenueLivenessEntry>();
        int reachable = 0;
        int unverified = 0;
        var gate = new object();

        using var semaphore = new SemaphoreSlim(_maxConcurrency);
        var tasks = targets.Select(async target =>
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var outcome = await ProbeUrlAsync(target.Item.SourceUrl!.Trim(), cancellationToken);
                lock (gate)
                {
                    if (outcome.Classification == ProbeClassification.Reachable)
                    {
                        reachable++;
                    }
                    else if (outcome.Classification == ProbeClassification.Unverified)
                    {
                        unverified++;
                    }
                    else
                    {
                        suspect.Add(new VenueLivenessEntry
                        {
                            ItemId = IomItemMapper.ToItemId(target.Source, target.Item.ExternalId),
                            Name = target.Item.Name,
                            Town = target.Item.Town,
                            Url = target.Item.SourceUrl!.Trim(),
                            Status = outcome.StatusCode?.ToString() ?? "NetworkError",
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

        var report = new VenueLivenessReport
        {
            CheckedAt = DateTimeOffset.UtcNow,
            TotalWithUrl = targets.Count,
            ReachableCount = reachable,
            UnverifiedCount = unverified,
            SuspectClosedCount = suspect.Count,
            SuspectClosed = suspect
                .OrderBy(s => s.Town ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToList()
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

    private async Task<ProbeOutcome> ProbeUrlAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var headRequest = new HttpRequestMessage(HttpMethod.Head, url);
            using var headResponse = await _httpClient.SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (headResponse.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            {
                using var getRequest = new HttpRequestMessage(HttpMethod.Get, url);
                using var getResponse = await _httpClient.SendAsync(getRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                return ClassifyStatus(getResponse.StatusCode);
            }

            return ClassifyStatus(headResponse.StatusCode);
        }
        catch (HttpRequestException ex)
        {
            if (ex.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError)
            {
                return new ProbeOutcome(ProbeClassification.SuspectClosed, null, $"Unreachable host ({ex.HttpRequestError}): {ex.Message}");
            }

            return new ProbeOutcome(ProbeClassification.Unverified, null, $"HTTP transport issue: {ex.Message}");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Timeouts and TLS hiccups are treated as unverified rather than closed to avoid false positives.
            return new ProbeOutcome(ProbeClassification.Unverified, null, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static ProbeOutcome ClassifyStatus(HttpStatusCode statusCode)
    {
        var code = (int)statusCode;
        if (code is >= 200 and < 400)
            return new ProbeOutcome(ProbeClassification.Reachable, code, "OK");

        if (statusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return new ProbeOutcome(ProbeClassification.SuspectClosed, code, $"HTTP {code} ({statusCode})");

        // 403/429/5xx are often WAFs, bot filters, or transient server errors.
        return new ProbeOutcome(ProbeClassification.Unverified, code, $"Transient or blocked status HTTP {code}");
    }

    private static bool TryParseHttpUri(string? raw, out Uri? uri)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var parsed) &&
            (parsed.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
             parsed.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            uri = parsed;
            return true;
        }

        uri = null;
        return false;
    }

    private enum ProbeClassification
    {
        Reachable,
        Unverified,
        SuspectClosed
    }

    private readonly record struct ProbeOutcome(ProbeClassification Classification, int? StatusCode, string Reason);
}
