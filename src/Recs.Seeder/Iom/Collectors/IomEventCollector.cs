using System.Text;
using System.Text.Json;
using Recs.Domain.ValueObjects;

namespace Recs.Seeder.Iom.Collectors;

public sealed record SourceCollectionOutcome(
    string SourceId,
    string SourceName,
    int ExtractedCount,
    bool SkippedByRobots,
    string? Error);

public sealed record CollectionRunSummary(
    IReadOnlyList<SourceCollectionOutcome> Sources,
    int RawExtractedTotal,
    int FinalEventCount,
    string? OutputPath)
{
    public string Render()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Isle of Man Event Collection Summary ===");
        foreach (var s in Sources)
        {
            if (s.SkippedByRobots)
                sb.AppendLine($"  [robots.txt] {s.SourceName} ({s.SourceId}): skipped");
            else if (!string.IsNullOrWhiteSpace(s.Error))
                sb.AppendLine($"  [error]      {s.SourceName} ({s.SourceId}): {s.Error}");
            else
                sb.AppendLine($"  [ok]         {s.SourceName} ({s.SourceId}): {s.ExtractedCount} extracted");
        }
        sb.AppendLine($"Total extracted (raw):   {RawExtractedTotal}");
        sb.AppendLine($"After dedup & filtering: {FinalEventCount}");
        if (!string.IsNullOrWhiteSpace(OutputPath))
            sb.AppendLine($"Output file:             {Path.GetFullPath(OutputPath)}");
        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// Polite, tiered event collector that iterates enabled entries in <c>sources.json</c>,
/// checks <c>robots.txt</c>, rate-limits per host, extracts events via iCal / WP-JSON / JSON-LD,
/// deduplicates and enriches coordinates, and writes canonical JSON for <see cref="IomJsonDataLoader"/>.
/// </summary>
public sealed class IomEventCollector
{
    private const string DefaultUserAgent = "Recs-IOM-EventCollector/1.0 (+https://github.com/jamesharrison2005/Recs)";

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true
    };

    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly int _minDelayPerHostMs;

    public IomEventCollector(
        HttpClient httpClient,
        TimeProvider? timeProvider = null,
        int minDelayPerHostMs = 1000)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _minDelayPerHostMs = Math.Max(0, minDelayPerHostMs);

        if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(DefaultUserAgent);
        }
    }

    public async Task<(IomCatalogDocument Document, CollectionRunSummary Summary)> CollectAsync(
        IomSourceRegistry registry,
        IReadOnlyDictionary<string, GeoLocation>? knownVenues = null,
        string? outputPath = null,
        CancellationToken cancellationToken = default)
    {
        var outcomes = new List<SourceCollectionOutcome>();
        var rawEvents = new List<IomCatalogItem>();
        var robotsCache = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var lastHostHit = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);

        foreach (var source in registry.Sources.Where(s => s.Enabled))
        {
            if (string.IsNullOrWhiteSpace(source.Url) || !Uri.TryCreate(source.Url, UriKind.Absolute, out var uri))
            {
                outcomes.Add(new SourceCollectionOutcome(source.Id, source.Name, 0, false, "Invalid URL"));
                continue;
            }

            try
            {
                await EnforceRateLimitAsync(uri.Host, lastHostHit, cancellationToken);

                var disallowedPaths = await GetDisallowedPathsAsync(uri, robotsCache, cancellationToken);
                if (IsDisallowed(uri.AbsolutePath, disallowedPaths))
                {
                    outcomes.Add(new SourceCollectionOutcome(source.Id, source.Name, 0, SkippedByRobots: true, Error: null));
                    continue;
                }

                var maxPages = Math.Clamp(source.MaxPages, 1, 10);
                var pageParam = string.IsNullOrWhiteSpace(source.PageQueryParam) ? "p" : source.PageQueryParam.Trim();
                int totalForSource = 0;
                string? sourceError = null;

                for (int page = 1; page <= maxPages; page++)
                {
                    var pageUri = page == 1 ? uri : AppendPageQuery(uri, pageParam, page);
                    if (page > 1 && IsDisallowed(pageUri.AbsolutePath, disallowedPaths))
                        break;

                    await EnforceRateLimitAsync(pageUri.Host, lastHostHit, cancellationToken);
                    using var response = await _httpClient.GetAsync(pageUri, cancellationToken);
                    lastHostHit[pageUri.Host] = _timeProvider.GetUtcNow();

                    if (!response.IsSuccessStatusCode)
                    {
                        if (page == 1)
                            sourceError = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
                        break;
                    }

                    var payload = await response.Content.ReadAsStringAsync(cancellationToken);
                    var scrapedAt = _timeProvider.GetUtcNow();
                    var extracted = ExtractByStrategy(payload, source, scrapedAt);
                    if (extracted.Count == 0)
                        break;

                    rawEvents.AddRange(StampSourceTrust(extracted, source, scrapedAt));
                    totalForSource += extracted.Count;
                }

                outcomes.Add(new SourceCollectionOutcome(source.Id, source.Name, totalForSource, false, sourceError));
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                var message = ex is TaskCanceledException
                    ? "Request timed out"
                    : $"{ex.GetType().Name}: {ex.Message}";
                outcomes.Add(new SourceCollectionOutcome(source.Id, source.Name, 0, false, message));
            }
        }

        var now = _timeProvider.GetUtcNow();
        var processed = EventDeduplicatorAndEnricher.Process(rawEvents, knownVenues, now);

        var document = new IomCatalogDocument
        {
            Source = "iom-collected",
            GeneratedAt = now,
            Items = processed.ToList()
        };

        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var serialized = JsonSerializer.Serialize(document, WriteOptions);
            await File.WriteAllTextAsync(outputPath, serialized, cancellationToken);
        }

        var summary = new CollectionRunSummary(outcomes, rawEvents.Count, processed.Count, outputPath);
        return (document, summary);
    }

    public static async Task<IomSourceRegistry> LoadRegistryAsync(string path, CancellationToken cancellationToken = default)
    {
        var json = await File.ReadAllTextAsync(path, cancellationToken);
        return JsonSerializer.Deserialize<IomSourceRegistry>(json, ReadOptions) ?? new IomSourceRegistry();
    }

    public static async Task<IReadOnlyDictionary<string, GeoLocation>> LoadVenueLookupAsync(
        string? venuesJsonPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(venuesJsonPath) || !File.Exists(venuesJsonPath))
            return new Dictionary<string, GeoLocation>(StringComparer.OrdinalIgnoreCase);

        var json = await File.ReadAllTextAsync(venuesJsonPath, cancellationToken);
        var doc = JsonSerializer.Deserialize<IomCatalogDocument>(json, ReadOptions);
        return doc is null
            ? new Dictionary<string, GeoLocation>(StringComparer.OrdinalIgnoreCase)
            : EventDeduplicatorAndEnricher.BuildVenueLookup(doc.Items);
    }

    internal static IReadOnlyList<IomCatalogItem> ExtractByStrategy(
        string payload,
        IomEventSource source,
        DateTimeOffset? utcNow = null)
    {
        var strategy = (source.Strategy ?? "auto").Trim().ToLowerInvariant();
        return strategy switch
        {
            "ical" => IcalEventExtractor.Extract(payload, source),
            "wp-json" => WpTribeEventExtractor.Extract(payload, source),
            "json-ld" => JsonLdEventExtractor.Extract(payload, source),
            "visit-iom" => VisitIomAdapter.Extract(payload, source),
            "villagaiety" => VillaGaietyAdapter.Extract(payload, source, utcNow),
            "mnh" => ManxNationalHeritageAdapter.Extract(payload, source),
            "mha-fixtures" => ManxHockeyFixturesAdapter.Extract(payload, source),
            "ticketsolve-xml" => TicketsolveXmlAdapter.Extract(payload, source),
            _ => AutoExtract(payload, source)
        };
    }

    private static IReadOnlyList<IomCatalogItem> AutoExtract(string payload, IomEventSource source)
    {
        var trimmed = payload.TrimStart();
        if (trimmed.StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            return IcalEventExtractor.Extract(payload, source);

        if (trimmed.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("<venues", StringComparison.OrdinalIgnoreCase))
            return TicketsolveXmlAdapter.Extract(payload, source);

        if (trimmed.StartsWith('{'))
        {
            var wpEvents = WpTribeEventExtractor.Extract(payload, source);
            if (wpEvents.Count > 0)
                return wpEvents;
        }

        return JsonLdEventExtractor.Extract(payload, source);
    }

    private async Task<IReadOnlyList<string>> GetDisallowedPathsAsync(
        Uri targetUri,
        Dictionary<string, IReadOnlyList<string>> cache,
        CancellationToken cancellationToken)
    {
        var origin = targetUri.GetLeftPart(UriPartial.Authority);
        if (cache.TryGetValue(origin, out var existing))
            return existing;

        try
        {
            var robotsUri = new Uri(new Uri(origin), "/robots.txt");
            using var resp = await _httpClient.GetAsync(robotsUri, cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                cache[origin] = Array.Empty<string>();
                return cache[origin];
            }

            var content = await resp.Content.ReadAsStringAsync(cancellationToken);
            var rules = ParseRobotsDisallow(content);
            cache[origin] = rules;
            return rules;
        }
        catch
        {
            cache[origin] = Array.Empty<string>();
            return cache[origin];
        }
    }

    internal static IReadOnlyList<string> ParseRobotsDisallow(string robotsTxt)
    {
        var disallowed = new List<string>();
        bool appliesToAll = false;

        foreach (var rawLine in robotsTxt.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var commentIdx = rawLine.IndexOf('#');
            var line = (commentIdx >= 0 ? rawLine[..commentIdx] : rawLine).Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            if (line.StartsWith("User-agent:", StringComparison.OrdinalIgnoreCase))
            {
                var agent = line["User-agent:".Length..].Trim();
                appliesToAll = agent == "*";
            }
            else if (appliesToAll && line.StartsWith("Disallow:", StringComparison.OrdinalIgnoreCase))
            {
                var path = line["Disallow:".Length..].Trim();
                if (!string.IsNullOrEmpty(path))
                    disallowed.Add(path);
            }
        }

        return disallowed;
    }

    private static bool IsDisallowed(string requestPath, IReadOnlyList<string> disallowedPaths)
    {
        foreach (var rule in disallowedPaths)
        {
            if (rule == "/" || requestPath.StartsWith(rule, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static IEnumerable<IomCatalogItem> StampSourceTrust(
        IReadOnlyList<IomCatalogItem> items,
        IomEventSource source,
        DateTimeOffset verifiedAt)
    {
        var (status, confidence) = source.ResolveTrustDefaults();
        var statusName = status.ToString();
        var sourceLabel = string.IsNullOrWhiteSpace(source.Name) ? source.Id : source.Name;

        foreach (var item in items)
        {
            yield return new IomCatalogItem
            {
                ExternalId = item.ExternalId,
                Name = item.Name,
                Type = item.Type,
                Category = item.Category,
                PriceTier = item.PriceTier,
                Latitude = item.Latitude,
                Longitude = item.Longitude,
                Venue = item.Venue,
                Town = item.Town,
                Tags = item.Tags,
                Description = item.Description,
                EventStart = item.EventStart,
                EventEnd = item.EventEnd,
                SourceUrl = item.SourceUrl,
                IsActive = item.IsActive,
                VerificationStatus = item.VerificationStatus ?? statusName,
                ConfidenceScore = item.ConfidenceScore ?? confidence,
                SourceName = item.SourceName ?? sourceLabel,
                LastVerifiedAt = item.LastVerifiedAt ?? verifiedAt
            };
        }
    }

    private static Uri AppendPageQuery(Uri baseUri, string pageParam, int page)
    {
        var builder = new UriBuilder(baseUri);
        var existing = builder.Query.TrimStart('?');
        var addition = $"{Uri.EscapeDataString(pageParam)}={page}";
        builder.Query = string.IsNullOrWhiteSpace(existing) ? addition : $"{existing}&{addition}";
        return builder.Uri;
    }

    private async Task EnforceRateLimitAsync(
        string host,
        Dictionary<string, DateTimeOffset> lastHostHit,
        CancellationToken cancellationToken)
    {
        if (_minDelayPerHostMs <= 0)
            return;

        if (lastHostHit.TryGetValue(host, out var lastHit))
        {
            var elapsedMs = (_timeProvider.GetUtcNow() - lastHit).TotalMilliseconds;
            var remainingMs = (int)Math.Ceiling(_minDelayPerHostMs - elapsedMs);
            if (remainingMs > 0)
            {
                await Task.Delay(remainingMs, cancellationToken);
            }
        }
    }
}
