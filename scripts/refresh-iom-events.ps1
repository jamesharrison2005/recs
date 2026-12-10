<#
.SYNOPSIS
    Refreshes Isle of Man events from trusted sources (sources.json), expands recurring
    community/sports templates, and upserts them into recs-iom.db.
.EXAMPLE
    .\scripts\refresh-iom-events.ps1
    .\scripts\refresh-iom-events.ps1 -RefreshVenues
#>
param(
    [switch]$RefreshVenues,
    [string]$Database = "Data Source=recs-iom.db",
    [int]$HorizonDays = 30
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    if ($RefreshVenues) {
        Write-Host "Refreshing Isle of Man venues from OpenStreetMap Overpass..."
        dotnet run --project src/Recs.Seeder -- --mode iom-overpass --out data/iom/osm-venues.json
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }

    Write-Host "Collecting upcoming Isle of Man events from data/iom/sources.json..."
    dotnet run --project src/Recs.Seeder -- --mode iom-collect --sources data/iom/sources.json --out data/iom/collected-events.json --venues data/iom/osm-venues.json
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $files = @("data/iom/osm-venues.json", "data/iom/events.json", "data/iom/collected-events.json") | Where-Object { Test-Path $_ }
    Write-Host "Upserting $($files -join ', ') + recurring events into $Database..."
    dotnet run --project src/Recs.Seeder -- --mode iom-json --files ($files -join ",") --recurring data/iom/recurring-events.json --horizon-days $HorizonDays --db $Database
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
