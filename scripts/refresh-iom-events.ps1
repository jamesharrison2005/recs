<#
.SYNOPSIS
    Refreshes Isle of Man events from trusted sources (sources.json), expands recurring
    community/sports/cycling templates, applies venue-overrides.json closures, and upserts
    everything into recs-iom.db.
.EXAMPLE
    .\scripts\refresh-iom-events.ps1
    .\scripts\refresh-iom-events.ps1 -RefreshVenues
    .\scripts\refresh-iom-events.ps1 -VerifyVenues
#>
param(
    [switch]$RefreshVenues,
    [switch]$VerifyVenues,
    [switch]$VerifyEvents,
    [string]$Database = "Data Source=recs-iom.db",
    [int]$HorizonDays = 30
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    if ($RefreshVenues) {
        Write-Host "Refreshing Isle of Man venues from OpenStreetMap Overpass..."
        dotnet run --project src/Recs.Seeder -- --mode iom-overpass --kind venues --out data/iom/osm-venues.json
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        Write-Host "Refreshing Isle of Man activities & leisure venues from OpenStreetMap Overpass..."
        dotnet run --project src/Recs.Seeder -- --mode iom-overpass --kind activities --out data/iom/osm-activities.json
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }

    if ($VerifyVenues) {
        Write-Host "Checking Isle of Man venue website liveness..."
        dotnet run --project src/Recs.Seeder -- --mode iom-verify-venues --files data/iom/osm-venues.json --out data/iom/suspect-closed.json
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }

    Write-Host "Collecting upcoming Isle of Man events from data/iom/sources.json..."
    dotnet run --project src/Recs.Seeder -- --mode iom-collect --sources data/iom/sources.json --out data/iom/collected-events.json --venues data/iom/osm-venues.json
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $files = @(
        "data/iom/osm-venues.json",
        "data/iom/osm-activities.json",
        "data/iom/activities.json",
        "data/iom/events.json",
        "data/iom/collected-events.json",
        "data/iom/strava-events.json",
        "data/iom/facebook-events.json"
    ) | Where-Object { Test-Path $_ }

    $argsList = @(
        "run", "--project", "src/Recs.Seeder", "--",
        "--mode", "iom-json",
        "--files", ($files -join ","),
        "--recurring", "data/iom/recurring-events.json",
        "--horizon-days", $HorizonDays,
        "--db", $Database
    )
    if (Test-Path "data/iom/venue-overrides.json") {
        $argsList += @("--overrides", "data/iom/venue-overrides.json")
    }

    Write-Host "Upserting $($files -join ', ') + recurring events + overrides into $Database..."
    & dotnet @argsList
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    if ($VerifyEvents) {
        Write-Host "Deep-verifying upcoming event links (next 14 days)..."
        dotnet run --project src/Recs.Seeder -- --mode iom-verify-events --files data/iom/collected-events.json,data/iom/events.json --horizon-days 14 --db $Database
        exit $LASTEXITCODE
    }

    exit 0
}
finally {
    Pop-Location
}
