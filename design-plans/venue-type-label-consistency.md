# Align item type labels to "Venue" on item cards and map popups

Written against: 3a31f42

## Evidence chain

- Surface: `src/Recs.Api/wwwroot/app.js` (`buildItemCard` line 302, `renderMap` line 532) rendered across For You (`#recsGrid`), Map (`#iomMap` Leaflet popups), Browse & Upcoming (`#browseGrid`), and My Ratings (`#ratingsGrid`) at `/`
- Problem: Items whose API `type` is `"Restaurant"` render with raw `"Restaurant"` / `RESTAURANT` labels on item card badges and map popups, even when their category is `Pub`, `Cafe`, `Heritage & Museums`, or `Arts & Culture` and even though every filter, legend, and counter in the same discovery flow calls them `"Venues"`.
- Design evidence: Every user-facing control in the UI maps `type="Restaurant"` to `"Venues"`:
  - Topbar subtitle (`src/Recs.Api/wwwroot/index.html` line 17): `Hybrid venues, activities, local sports & events recommender`
  - For You filter pill (`src/Recs.Api/wwwroot/index.html` line 151): `<button class="pill" data-filter="Restaurant" data-weekend="false">Venues</button>`
  - Map legend (`src/Recs.Api/wwwroot/index.html` line 178): `<span class="dot dot-venue"></span> Venues`
  - Browse type filter (`src/Recs.Api/wwwroot/index.html` line 193): `<option value="Restaurant">Venues</option>`
  - Topbar catalog stats (`src/Recs.Api/wwwroot/app.js` lines 140, 150): queries `/items?type=Restaurant&limit=1` and displays `${venuesData.total ?? 0} venues`
  - Meanwhile, `JsonStringEnumConverter` (`src/Recs.Api/Program.cs` line 16) serializes `ItemType.Restaurant` (`src/Recs.Domain/Enums/ItemType.cs` line 5) as `"Restaurant"`, which `buildItemCard` (`src/Recs.Api/wwwroot/app.js` line 302) and `renderMap` (`src/Recs.Api/wwwroot/app.js` line 532) output directly via `${escapeHtml(item.type)}`.
- Owner: `src/Recs.Api/wwwroot/app.js`
- Scope and affected surfaces: Item cards in For You, Browse & Upcoming, and My Ratings, plus Leaflet marker popups on the Map tab.
- Uncertainty: None — `ItemType` (`src/Recs.Domain/Enums/ItemType.cs` lines 3–8) has exactly three enum values (`Restaurant`, `Event`, `Activity`), and the UI already establishes `"Venue"`/`"Venues"`, `"Activity"`/`"Activities"`, and `"Event"`/`"Events"` as its display taxonomy.

## Design decision

Add a small display-label formatter `formatItemType(type)` in `src/Recs.Api/wwwroot/app.js` that maps `"Restaurant"` to `"Venue"` while returning `"Event"`, `"Activity"`, and any other type string unchanged, and use it in both `buildItemCard` and `renderMap`. Keeping the mapping in the UI presentation layer preserves the backend `ItemType` enum and API query parameters (`?itemType=Restaurant`, `?type=Restaurant`) while eliminating the user-facing `"Venues"` vs `"RESTAURANT"` contradiction across cards and map popups.

## Reuse

- Existing `escapeHtml(...)` and `formatEventDate(...)` presentation helper pattern in `src/Recs.Api/wwwroot/app.js` (lines 30–67)
- Existing `.badge-restaurant` amber badge styling (`src/Recs.Api/wwwroot/styles.css` line 509) and `#d97706` map pin color (`src/Recs.Api/wwwroot/app.js` line 517)
- Exemplar: `src/Recs.Api/wwwroot/index.html` lines 151, 178, 193 and `src/Recs.Api/wwwroot/app.js` line 150, where `Restaurant` items are consistently labeled `Venues`

No backend enum change, CSS class rename, or new visual primitive is required.

## Changes

1. `src/Recs.Api/wwwroot/app.js` (near formatting helpers, lines 48–68)
   - Change: Add helper:
     ```js
     function formatItemType(type) {
       return type === "Restaurant" ? "Venue" : String(type ?? "");
     }
     ```
   - Preserve: All API request parameters (`data-filter="Restaurant"`, `type=Restaurant`, `item.type === "Event"`, `item.type === "Activity"` checks) and CSS class names (`.badge-restaurant`).
   - Verify: `formatItemType("Restaurant")` returns `"Venue"`, `formatItemType("Event")` returns `"Event"`, and `formatItemType("Activity")` returns `"Activity"`.

2. `src/Recs.Api/wwwroot/app.js` (`buildItemCard`, line 302)
   - Change: Replace `<span class="badge ${typeBadgeClass}">${escapeHtml(item.type)}</span>` with `<span class="badge ${typeBadgeClass}">${escapeHtml(formatItemType(item.type))}</span>`.
   - Preserve: `.badge` uppercase styling (rendering `VENUE`, `EVENT`, `ACTIVITY`), `.badge-restaurant` amber colors, and adjacent `.badge-category`.
   - Verify: Venue cards (pubs, cafes, restaurants, museums, theatres) in For You, Browse & Upcoming, and My Ratings show `VENUE` in the amber type badge.

3. `src/Recs.Api/wwwroot/app.js` (`renderMap`, line 532)
   - Change: Replace `${escapeHtml(item.type)} · ${escapeHtml(item.category)}` inside `.bindPopup(...)` with `${escapeHtml(formatItemType(item.type))} · ${escapeHtml(item.category)}`.
   - Preserve: Pin colors (`#0d9488`, `#2563eb`, `#d97706`), distance/travel line, event date, and external link markup.
   - Verify: Clicking an amber (`Venues`) pin on the Map tab displays `Venue · <Category>` in its popup, matching the `Venues` legend directly above the map.

## Scope

- Inherit: All cards built by `buildItemCard` (For You, Browse & Upcoming, My Ratings) and all marker popups built by `renderMap`.
- Verify: `Event` and `Activity` cards/popups continue showing `EVENT` / `Event` and `ACTIVITY` / `Activity`; filtering by the `Venues` pill (`data-filter="Restaurant"`) and Browse `Venues` dropdown (`value="Restaurant"`) continues calling the API with `Restaurant`.
- Exclude: Renaming the C# `ItemType.Restaurant` enum, changing API endpoints or query contracts, or renaming `.badge-restaurant` in `styles.css`.

## Validation

- Product: Filter For You by `Venues`, open the Map tab and click an amber pin, filter Browse & Upcoming by `Venues`, and rate a venue then view My Ratings; every venue displays `VENUE` / `Venue` consistently with the filter and legend labels.
- Interface: Confirm `Event` and `Activity` items still display `EVENT` / `Event` and `ACTIVITY` / `Activity`, and that badge wrapping on narrow mobile cards (`375px`) remains clean (`VENUE` is shorter than `RESTAURANT`).
- System: Confirm `formatItemType` is the single presentation mapping in `app.js` with no duplicated inline ternaries.
- Repository: `dotnet test -c Release` → all tests pass with 0 warnings and 0 errors (and manual browser check at `/` when running `dotnet run --project src/Recs.Api`).

## Stop conditions

- Stop if the backend API changes `ItemType.Restaurant`'s serialized name or adds new `ItemType` enum members whose display labels differ from their enum names.
- Stop if any other file under `src/Recs.Api/wwwroot/` renders raw `item.type` strings outside `buildItemCard` and `renderMap`.

## Design documentation

- After acceptance and validation: None (no `DESIGN.md` or surface-local design documentation exists in this repository).
