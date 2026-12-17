# Restore dark-header styling and compact width on topbar User ID input

Written against: 3a31f42

## Evidence chain

- Surface: `src/Recs.Api/wwwroot/index.html` (`<header class="topbar">`, `<div class="user-bar">`, `#userIdInput`), served at `/` by `src/Recs.Api/Program.cs` (`UseDefaultFiles` / `UseStaticFiles`)
- Problem: The `#userIdInput` text input in the persistent `.topbar` loses its intended translucent dark-header styling and compact `145px` width, instead rendering with a `#fff` light-surface background, `--border` outline, dark `--text` ink, and `width: 100%` (which forces wrapping inside `.user-bar`).
- Design evidence: `src/Recs.Api/wwwroot/styles.css` lines 84–91 (`.user-bar input`) declares `background: rgba(255, 255, 255, 0.12)`, `border: 1px solid rgba(255, 255, 255, 0.25)`, `color: #fff`, `padding: 7px 10px`, `border-radius: 8px`, and `width: 145px` alongside sibling `.user-bar .persona-select` (lines 93–102) and `.btn-secondary` (lines 364–368). However, the base form-control rule at `src/Recs.Api/wwwroot/styles.css` lines 201–215 matches `input[type="text"]` with identical CSS specificity `(0, 1, 1)` later in the stylesheet, overriding `width`, `padding`, `border`, `background`, and `color` on `<input id="userIdInput" type="text" ... />` (`src/Recs.Api/wwwroot/index.html` line 32).
- Owner: `src/Recs.Api/wwwroot/styles.css`
- Scope and affected surfaces: Persistent `.topbar` `.user-bar` across all 5 tabs (`For You`, `Map`, `Browse & Upcoming`, `My Ratings`, `+ Submit Event`) at `/`.
- Uncertainty: None — the CSS specificity `(0, 1, 1)` tie and later source order are deterministic in `src/Recs.Api/wwwroot/styles.css`.

## Design decision

Qualify the existing `.user-bar input` selector at `src/Recs.Api/wwwroot/styles.css` line 84 as `.user-bar input[type="text"]` (specificity `(0, 2, 1)`). This raises specificity above the base `input[type="text"]` rule `(0, 1, 1)` at line 201 without duplicating styles or disturbing any light-surface text inputs elsewhere in the app, restoring the exact dark-header presentation and `145px` inline width already authored for `#userIdInput`.

## Reuse

- Existing `.user-bar input` declaration block (`src/Recs.Api/wwwroot/styles.css` lines 84–91)
- Existing base `input[type="text"]` rule (`src/Recs.Api/wwwroot/styles.css` lines 201–215) still supplies inherited `font-size: 0.9rem` and `font-family: inherit`
- Exemplar: `.user-bar .persona-select` (`src/Recs.Api/wwwroot/styles.css` lines 93–102), which already beats base `select` (`(0, 2, 0)` vs `(0, 0, 1)`) to maintain translucent dark-header styling and compact inline sizing

No new CSS class, variable, or primitive is required.

## Changes

1. `src/Recs.Api/wwwroot/styles.css` (line 84)
   - Change: Replace the selector `.user-bar input` with `.user-bar input[type="text"]`, keeping all existing declarations (`background: rgba(255, 255, 255, 0.12)`, `border: 1px solid rgba(255, 255, 255, 0.25)`, `color: #fff`, `padding: 7px 10px`, `border-radius: 8px`, `width: 145px`).
   - Preserve: All base form-control styles at lines 201–215 (`#tagsInput`, `#evName`, `#evTags`, and all sidebar/form inputs), `.user-bar .persona-select` (lines 93–102), and `.user-bar` flex wrapping (`flex-wrap: wrap`).
   - Verify: In DevTools Computed styles for `#userIdInput`, `width` resolves to `145px`, `background-color` resolves to `rgba(255, 255, 255, 0.12)`, `color` resolves to `rgb(255, 255, 255)`, and `#userIdInput` sits inline between `#personaPreset` and `#loadUserBtn` on desktop viewports.

## Scope

- Inherit: `#userIdInput` in `src/Recs.Api/wwwroot/index.html` line 32 across all tabs.
- Verify: Sibling controls inside `.user-bar` (`#personaPreset`, `#loadUserBtn`, `#catalogStats`) and light-surface text inputs outside `.user-bar` (`#tagsInput`, `#evName`, `#evTags`).
- Exclude: Any changes to `index.html`, `app.js`, persona dropdown behavior, or other `.topbar` tokens.

## Validation

- Product: Switch between persona presets and enter a custom User ID in the topbar (`iom-local`, `iom-cyclist-01`, custom string) and click `Load`; header remains compact and readable.
- Interface: Inspect `/` at desktop (`1280px` / `1440px`), tablet (`920px`), and mobile (`375px`) widths. Confirm `#userIdInput` stays `145px` wide with dark translucent fill and white text, aligns vertically with `#personaPreset` and `#loadUserBtn`, and wraps cleanly only when the viewport narrows.
- System: Confirm `.user-bar input[type="text"]` reuses the existing rule block with no new parallel classes or `!important` overrides.
- Repository: `dotnet test -c Release` → all tests pass with 0 warnings and 0 errors (and manual browser check at `/` when running `dotnet run --project src/Recs.Api`).

## Stop conditions

- Stop if `src/Recs.Api/wwwroot/index.html` changes `#userIdInput` to a different `type` attribute (e.g., `type="search"`) or removes it from `.user-bar`.
- Stop if another stylesheet or inline style overrides `#userIdInput` after `styles.css`.

## Design documentation

- After acceptance and validation: None (no `DESIGN.md` or surface-local design documentation exists in this repository).
