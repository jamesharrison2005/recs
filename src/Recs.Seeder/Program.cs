using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Recs.Infrastructure;
using Recs.Infrastructure.Persistence;
using Recs.Seeder;
using Recs.Seeder.Iom;
using Recs.Seeder.Iom.Collectors;

// Check for Isle of Man modes before falling through to the default Yelp seeder.
var mode = GetArgValue(args, "--mode") ?? "yelp";
if (mode.Equals("iom-overpass", StringComparison.OrdinalIgnoreCase))
{
    var kind = GetArgValue(args, "--kind") ?? "venues";
    var isActivities = kind.Equals("activities", StringComparison.OrdinalIgnoreCase);
    var outputPath = GetArgValue(args, "--out") ?? (isActivities ? "data/iom/osm-activities.json" : "data/iom/osm-venues.json");
    try
    {
        if (isActivities)
        {
            Console.WriteLine("Fetching Isle of Man activities & leisure venues from OpenStreetMap Overpass API...");
            var doc = await OverpassVenueExporter.FetchAndWriteActivitiesAsync(outputPath);
            Console.WriteLine($"Wrote {doc.Items.Count:N0} Isle of Man activities to {Path.GetFullPath(outputPath)}");
        }
        else
        {
            Console.WriteLine("Fetching Isle of Man hospitality venues from OpenStreetMap Overpass API...");
            var doc = await OverpassVenueExporter.FetchAndWriteAsync(outputPath);
            Console.WriteLine($"Wrote {doc.Items.Count:N0} Isle of Man venues to {Path.GetFullPath(outputPath)}");
        }
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Overpass export failed: {ex.GetType().Name}: {ex.Message}");
        return 1;
    }
}

if (mode.Equals("iom-verify-venues", StringComparison.OrdinalIgnoreCase))
{
    var filesArg = GetArgValue(args, "--files") ?? "data/iom/osm-venues.json";
    var outputPath = GetArgValue(args, "--out") ?? "data/iom/suspect-closed.json";
    var files = SplitPaths(filesArg);

    foreach (var path in files)
    {
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"Input JSON file not found: {path}");
            return 1;
        }
    }

    try
    {
        var docs = new List<IomCatalogDocument>();
        var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        foreach (var path in files)
        {
            var json = await File.ReadAllTextAsync(path);
            var doc = JsonSerializer.Deserialize<IomCatalogDocument>(json, jsonOptions);
            if (doc is not null)
                docs.Add(doc);
        }

        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Recs-IOM-VenueVerifier/1.0");

        Console.WriteLine($"Checking venue website liveness across {docs.Sum(d => d.Items.Count):N0} catalog entries...");
        var checker = new VenueLivenessChecker(httpClient);
        var report = await checker.CheckCatalogAsync(docs, outputPath);

        Console.WriteLine($"Checked {report.TotalWithUrl} venues with websites:");
        Console.WriteLine($"  Reachable:      {report.ReachableCount}");
        Console.WriteLine($"  Unverified:     {report.UnverifiedCount}");
        Console.WriteLine($"  Suspect closed: {report.SuspectClosedCount}");
        Console.WriteLine($"Report written to {Path.GetFullPath(outputPath)}");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Venue verification failed: {ex.GetType().Name}: {ex.Message}");
        return 1;
    }
}

if (mode.Equals("iom-verify-events", StringComparison.OrdinalIgnoreCase))
{
    var filesArg = GetArgValue(args, "--files") ?? "data/iom/collected-events.json,data/iom/events.json";
    var outputPath = GetArgValue(args, "--out") ?? "data/iom/suspect-events.json";
    var horizonArg = GetArgValue(args, "--horizon-days");
    var dbArg = GetArgValue(args, "--db");
    var files = SplitPaths(filesArg);

    foreach (var path in files)
    {
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"Input JSON file not found: {path}");
            return 1;
        }
    }

    var horizonDays = int.TryParse(horizonArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedH) && parsedH > 0
        ? parsedH
        : 14;

    try
    {
        var docs = new List<IomCatalogDocument>();
        var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        foreach (var path in files)
        {
            var json = await File.ReadAllTextAsync(path);
            var doc = JsonSerializer.Deserialize<IomCatalogDocument>(json, jsonOptions);
            if (doc is not null)
                docs.Add(doc);
        }

        RecsDbContext? verifyDb = null;
        ServiceProvider? verifyProvider = null;
        AsyncServiceScope? verifyScope = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(dbArg))
            {
                var verifyConfig = new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = dbArg })
                    .Build();
                var verifyServices = new ServiceCollection();
                verifyServices.AddInfrastructure(verifyConfig);
                verifyProvider = verifyServices.BuildServiceProvider();
                verifyScope = verifyProvider.CreateAsyncScope();
                verifyDb = verifyScope.Value.ServiceProvider.GetRequiredService<RecsDbContext>();
            }

            using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Recs-IOM-EventVerifier/1.0");

            Console.WriteLine($"Verifying upcoming event links (next {horizonDays} days)...");
            var verifier = new EventLivenessVerifier(httpClient);
            var report = await verifier.VerifyUpcomingEventsAsync(docs, horizonDays, verifyDb, outputPath);

            Console.WriteLine($"Checked {report.CheckedCount} upcoming event pages:");
            Console.WriteLine($"  Confirmed live:    {report.ConfirmedLiveCount}");
            Console.WriteLine($"  Unverified:        {report.UnverifiedCount}");
            Console.WriteLine($"  Flagged/cancelled: {report.FlaggedCancelledCount}");
            Console.WriteLine($"Report written to {Path.GetFullPath(outputPath)}");
            return 0;
        }
        finally
        {
            if (verifyScope.HasValue)
                await verifyScope.Value.DisposeAsync();
            if (verifyProvider is not null)
                await verifyProvider.DisposeAsync();
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Event verification failed: {ex.GetType().Name}: {ex.Message}");
        return 1;
    }
}

if (mode.Equals("iom-seed-ratings", StringComparison.OrdinalIgnoreCase))
{
    var dbArg = GetArgValue(args, "--db") ?? "Data Source=recs-iom.db";
    var usersArg = GetArgValue(args, "--users-per-persona");
    var ratingsArg = GetArgValue(args, "--ratings-per-user");
    var seedArg = GetArgValue(args, "--seed");

    var usersPerArchetype = int.TryParse(usersArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedUsers) && parsedUsers > 0
        ? parsedUsers
        : 25;
    var ratingsPerUser = int.TryParse(ratingsArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedRatings) && parsedRatings > 0
        ? parsedRatings
        : 36;
    var randomSeed = int.TryParse(seedArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSeed)
        ? parsedSeed
        : 20261217;

    var seedConfig = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = dbArg
        })
        .Build();
    var seedServices = new ServiceCollection();
    seedServices.AddInfrastructure(seedConfig);

    await using var seedProvider = seedServices.BuildServiceProvider();
    await using var seedScope = seedProvider.CreateAsyncScope();
    var seedContext = seedScope.ServiceProvider.GetRequiredService<RecsDbContext>();

    Console.WriteLine($"Database: {ResolveDatabaseFile(seedContext)}");
    var personaSeeder = new IomPersonaRatingSeeder(seedContext);
    var personaSummary = await personaSeeder.SeedAsync(usersPerArchetype, ratingsPerUser, randomSeed);
    Console.WriteLine(personaSummary.Render());
    return 0;
}

if (mode.Equals("iom-strava", StringComparison.OrdinalIgnoreCase))
{
    var clubsPath = GetArgValue(args, "--clubs") ?? "data/iom/strava-clubs.json";
    var outputPath = GetArgValue(args, "--out") ?? "data/iom/strava-events.json";
    var token = GetArgValue(args, "--strava-token") ?? Environment.GetEnvironmentVariable("STRAVA_ACCESS_TOKEN");
    var importDbArg = GetArgValue(args, "--import-db");

    if (!File.Exists(clubsPath))
    {
        Console.Error.WriteLine($"Strava clubs registry not found: {clubsPath}");
        return 1;
    }

    if (string.IsNullOrWhiteSpace(token))
    {
        Console.Error.WriteLine("Strava access token is required via --strava-token or STRAVA_ACCESS_TOKEN environment variable.");
        return 1;
    }

    try
    {
        var registry = await StravaClubCollector.LoadRegistryAsync(clubsPath);
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var collector = new StravaClubCollector(httpClient);
        var (_, summary) = await collector.CollectAsync(registry, token, outputPath);
        Console.WriteLine(summary.Render());

        if (!string.IsNullOrWhiteSpace(importDbArg))
        {
            await ImportSingleFileToDbAsync(outputPath, importDbArg);
        }

        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Strava club sync failed: {ex.GetType().Name}: {ex.Message}");
        return 1;
    }
}

if (mode.Equals("iom-facebook", StringComparison.OrdinalIgnoreCase))
{
    var pagesPath = GetArgValue(args, "--pages") ?? "data/iom/facebook-pages.json";
    var outputPath = GetArgValue(args, "--out") ?? "data/iom/facebook-events.json";
    var importDbArg = GetArgValue(args, "--import-db");

    if (!File.Exists(pagesPath))
    {
        Console.Error.WriteLine($"Facebook pages registry not found: {pagesPath}");
        return 1;
    }

    try
    {
        var registry = await FacebookPageEventsCollector.LoadRegistryAsync(pagesPath);
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var collector = new FacebookPageEventsCollector(httpClient);
        var (_, summary) = await collector.CollectAsync(registry, outputPath);
        Console.WriteLine(summary.Render());

        if (!string.IsNullOrWhiteSpace(importDbArg))
        {
            await ImportSingleFileToDbAsync(outputPath, importDbArg);
        }

        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Facebook Page sync failed: {ex.GetType().Name}: {ex.Message}");
        return 1;
    }
}

if (mode.Equals("iom-collect", StringComparison.OrdinalIgnoreCase))
{
    var sourcesPath = GetArgValue(args, "--sources") ?? "data/iom/sources.json";
    var outputPath = GetArgValue(args, "--out") ?? "data/iom/collected-events.json";
    var venuesPath = GetArgValue(args, "--venues");
    var importDbArg = GetArgValue(args, "--import-db");

    if (!File.Exists(sourcesPath))
    {
        Console.Error.WriteLine($"Sources registry not found: {sourcesPath}");
        return 1;
    }

    try
    {
        var registry = await IomEventCollector.LoadRegistryAsync(sourcesPath);
        var venueLookup = await IomEventCollector.LoadVenueLookupAsync(venuesPath);

        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var collector = new IomEventCollector(httpClient);
        var (_, summary) = await collector.CollectAsync(registry, venueLookup, outputPath);
        Console.WriteLine(summary.Render());

        if (!string.IsNullOrWhiteSpace(importDbArg) && summary.FinalEventCount > 0)
        {
            var importConfig = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = importDbArg
                })
                .Build();
            var importServices = new ServiceCollection();
            importServices.AddInfrastructure(importConfig);

            await using var importProvider = importServices.BuildServiceProvider();
            await using var importScope = importProvider.CreateAsyncScope();
            var importContext = importScope.ServiceProvider.GetRequiredService<RecsDbContext>();
            var importLoader = new IomJsonDataLoader(importContext);
            var importSummary = await importLoader.ImportFilesAsync([outputPath]);
            Console.WriteLine();
            Console.WriteLine(importSummary.Render());
        }

        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Event collection failed: {ex.GetType().Name}: {ex.Message}");
        return 1;
    }
}

if (mode.Equals("iom-json", StringComparison.OrdinalIgnoreCase))
{
    var filesArg = GetArgValue(args, "--files");
    var recurringArg = GetArgValue(args, "--recurring");
    var overridesArg = GetArgValue(args, "--overrides");
    var horizonArg = GetArgValue(args, "--horizon-days");
    var dbArg = GetArgValue(args, "--db");

    var catalogFiles = SplitPaths(filesArg);
    var recurringFiles = SplitPaths(recurringArg);
    var overrideFiles = SplitPaths(overridesArg);

    if (catalogFiles.Count == 0 && recurringFiles.Count == 0 && overrideFiles.Count == 0)
    {
        Console.Error.WriteLine("At least one file must be supplied via --files, --recurring, or --overrides.");
        PrintUsage();
        return 1;
    }

    foreach (var path in catalogFiles.Concat(recurringFiles).Concat(overrideFiles))
    {
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"Input JSON file not found: {path}");
            return 1;
        }
    }

    var horizonDays = int.TryParse(horizonArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedHorizon) && parsedHorizon > 0
        ? parsedHorizon
        : 30;

    var configBuilder = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
        .AddEnvironmentVariables();

    if (!string.IsNullOrWhiteSpace(dbArg))
    {
        configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = dbArg
        });
    }

    var iomConfig = configBuilder.Build();
    var iomServices = new ServiceCollection();
    iomServices.AddInfrastructure(iomConfig);

    await using var iomProvider = iomServices.BuildServiceProvider();
    await using var iomScope = iomProvider.CreateAsyncScope();
    var iomContext = iomScope.ServiceProvider.GetRequiredService<RecsDbContext>();

    Console.WriteLine($"Database: {ResolveDatabaseFile(iomContext)}");
    var iomLoader = new IomJsonDataLoader(iomContext);
    var iomSummary = await iomLoader.ImportFilesAsync(
        catalogFiles,
        recurringFiles,
        horizonDays,
        overrideFilePaths: overrideFiles.Count > 0 ? overrideFiles : null);
    Console.WriteLine(iomSummary.Render());
    return 0;
}

// The loader is built before the run so that its summary is reachable from the catch block. A
// failure part way through a multi-minute run would otherwise leave only an exception message,
// with no record of how far the run actually got.
SeedDataLoader? loader = null;

try
{
    var configuration = SeedConfiguration.Build(args);

    var options = SeedOptions.FromConfiguration(configuration);

    if (options.Validate() is { } problem)
    {
        Console.Error.WriteLine($"Invalid options: {problem}");
        Console.Error.WriteLine();
        PrintUsage();
        return 1;
    }

    if (!File.Exists(options.BusinessFilePath))
    {
        Console.Error.WriteLine($"Business file not found: {options.BusinessFilePath}");
        return 1;
    }

    if (!File.Exists(options.ReviewFilePath))
    {
        Console.Error.WriteLine($"Review file not found: {options.ReviewFilePath}");
        return 1;
    }

    // Reuses the same DI wiring the API uses, so the seeder and the API resolve an identical
    // DbContext against an identical connection string.
    var services = new ServiceCollection();
    services.AddInfrastructure(configuration);

    await using var provider = services.BuildServiceProvider();

    await using var scope = provider.CreateAsyncScope();
    var context = scope.ServiceProvider.GetRequiredService<RecsDbContext>();
    Console.WriteLine($"Database: {ResolveDatabaseFile(context)}");

    loader = new SeedDataLoader(context, options, Console.WriteLine);
    var summary = await loader.RunAsync();

    Console.WriteLine(summary.Render());

    return 0;
}
catch (Exception ex)
{
    // The summary comes first: it is what the run managed to do, and it is the part that tells
    // you whether the failure came before or after any data was written.
    if (loader is not null)
    {
        Console.Error.WriteLine();
        Console.Error.WriteLine("=== Seed run summary (run did not complete) ===");
        Console.Error.WriteLine(loader.Summary.Render());
    }

    // Type and stack as well as the message: a bare message is rarely enough to tell a missing
    // migration from a malformed row from a locked database file.
    Console.Error.WriteLine($"Seed failed: {ex.GetType().Name}: {ex.Message}");
    Console.Error.WriteLine(ex.StackTrace);

    return 1;
}

/// <summary>
/// The file the context is actually writing to. A relative connection string such as
/// "Data Source=recs.db" is resolved by SQLite against the process working directory, so the
/// connection string is not a path and cannot be printed as one: doing so produces
/// "C:\...\repo Data Source=C:\...\repo\recs.db". The connection's own DataSource is the file, and
/// GetFullPath expands it the same way the provider does.
/// </summary>
static string ResolveDatabaseFile(RecsDbContext context)
{
    if (context.Database.GetDbConnection() is SqliteConnection connection &&
        !string.IsNullOrWhiteSpace(connection.DataSource))
    {
        return Path.GetFullPath(connection.DataSource);
    }

    return context.Database.GetConnectionString() ?? "(unset)";
}

static void PrintUsage()
{
    Console.Error.WriteLine("Usage:");
    Console.Error.WriteLine("  Yelp NDJSON mode (default):");
    Console.Error.WriteLine("    dotnet run --project src/Recs.Seeder -- --businesses <path> --reviews <path> [options]");
    Console.Error.WriteLine();
    Console.Error.WriteLine("  Isle of Man canonical JSON import mode:");
    Console.Error.WriteLine("    dotnet run --project src/Recs.Seeder -- --mode iom-json --files data/iom/osm-venues.json,data/iom/osm-activities.json,data/iom/events.json [--recurring data/iom/recurring-events.json] [--overrides data/iom/venue-overrides.json] [--horizon-days 30] [--db \"Data Source=recs-iom.db\"]");
    Console.Error.WriteLine();
    Console.Error.WriteLine("  Isle of Man OpenStreetMap Overpass export (venues or activities):");
    Console.Error.WriteLine("    dotnet run --project src/Recs.Seeder -- --mode iom-overpass [--kind venues|activities] --out data/iom/osm-venues.json");
    Console.Error.WriteLine();
    Console.Error.WriteLine("  Isle of Man venue website liveness verifier (flags suspect closed venues):");
    Console.Error.WriteLine("    dotnet run --project src/Recs.Seeder -- --mode iom-verify-venues --files data/iom/osm-venues.json --out data/iom/suspect-closed.json");
    Console.Error.WriteLine();
    Console.Error.WriteLine("  Isle of Man upcoming event link & cancellation verifier:");
    Console.Error.WriteLine("    dotnet run --project src/Recs.Seeder -- --mode iom-verify-events --files data/iom/collected-events.json,data/iom/events.json [--horizon-days 14] [--db \"Data Source=recs-iom.db\"]");
    Console.Error.WriteLine();
    Console.Error.WriteLine("  Isle of Man starter persona & ratings seeder (enables Hybrid ML training on recs-iom.db):");
    Console.Error.WriteLine("    dotnet run --project src/Recs.Seeder -- --mode iom-seed-ratings [--users-per-persona 25] [--ratings-per-user 36] [--db \"Data Source=recs-iom.db\"]");
    Console.Error.WriteLine();
    Console.Error.WriteLine("  Isle of Man trusted-source event collector (iCal / WP-JSON / JSON-LD / Ticketsolve):");
    Console.Error.WriteLine("    dotnet run --project src/Recs.Seeder -- --mode iom-collect --sources data/iom/sources.json --out data/iom/collected-events.json [--venues data/iom/osm-venues.json] [--import-db \"Data Source=recs-iom.db\"]");
    Console.Error.WriteLine();
    Console.Error.WriteLine("  Isle of Man Strava Club events sync (requires STRAVA_ACCESS_TOKEN or --strava-token):");
    Console.Error.WriteLine("    dotnet run --project src/Recs.Seeder -- --mode iom-strava --clubs data/iom/strava-clubs.json --out data/iom/strava-events.json [--import-db \"Data Source=recs-iom.db\"]");
    Console.Error.WriteLine();
    Console.Error.WriteLine("  Isle of Man opt-in Facebook Page events sync (Meta Graph API Page tokens via env vars):");
    Console.Error.WriteLine("    dotnet run --project src/Recs.Seeder -- --mode iom-facebook --pages data/iom/facebook-pages.json --out data/iom/facebook-events.json [--import-db \"Data Source=recs-iom.db\"]");
    Console.Error.WriteLine();
    Console.Error.WriteLine("Yelp options (overridable in appsettings.json under \"Seed\"):");
    Console.Error.WriteLine("  --city <name>                    default: Nashville");
    Console.Error.WriteLine("  --state <code>                   optional second location filter");
    Console.Error.WriteLine("  --max-businesses <n>             default: 5000");
    Console.Error.WriteLine("  --max-users <n>                  default: 20000");
    Console.Error.WriteLine("  --max-reviews <n>                default: 200000");
    Console.Error.WriteLine("  --min-ratings-per-user <n>       default: 5");
    Console.Error.WriteLine("  --min-ratings-per-item <n>       default: 5");
    Console.Error.WriteLine("  --batch-size <n>                 default: 1000");
    Console.Error.WriteLine("  --ConnectionStrings:DefaultConnection \"Data Source=<abs path>\"");
    Console.Error.WriteLine();
    Console.Error.WriteLine("Re-running is safe: existing rows are left alone (Yelp) or updated in place (IoM JSON).");
}

static string? GetArgValue(string[] args, string flag)
{
    for (int i = 0; i < args.Length; i++)
    {
        if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            return args[i + 1];

        var prefix = flag + "=";
        if (args[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return args[i][prefix.Length..];
    }
    return null;
}

static async Task ImportSingleFileToDbAsync(string filePath, string connectionString)
{
    var importConfig = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connectionString
        })
        .Build();
    var importServices = new ServiceCollection();
    importServices.AddInfrastructure(importConfig);

    await using var importProvider = importServices.BuildServiceProvider();
    await using var importScope = importProvider.CreateAsyncScope();
    var importContext = importScope.ServiceProvider.GetRequiredService<RecsDbContext>();
    var importLoader = new IomJsonDataLoader(importContext);
    var importSummary = await importLoader.ImportFilesAsync([filePath]);
    Console.WriteLine();
    Console.WriteLine(importSummary.Render());
}

static List<string> SplitPaths(string? value) =>
    string.IsNullOrWhiteSpace(value)
        ? new List<string>()
        : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();