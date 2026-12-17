# Fix cascade order so travel-time badges preserve natural casing

Written against: 3a31f42

## Evidence chain

- Surface: `src/Recs.Api/wwwroot/styles.css` (`.travel-badge` lines 324–328 vs `.badge` lines 498–505) and `src/Recs.Api/wwwroot/app.js` (`buildItemCard` line 265), rendered in the For You recommendation grid (`#recsGrid`) at `/`
- Problem: Travel-time badges on recommendation cards render in all-caps (e.g., `~12 MIN DRIVE`) despite explicitly declaring `text-transform: none` in CSS and explicitly calling `.toLowerCase()` on the travel mode in JavaScript, clashing with adjacent lowercase/sentence-case metadata badges (`3.4 km`, `✓ Verified`, `Hybrid`).
- Design evidence:
  - `src/Recs.Api/wwwroot/styles.css` lines 324–328 declares `.travel-badge { background: #dcfce7; color: #166534; text-transform: none; }` with specificity `(0, 1, 0)`.
  - `src/Recs.Api/wwwroot/app.js` line 265 renders `<span class="badge travel-badge">~${meta.estimatedTravelMinutes} min ${escapeHtml((meta.travelMode ?? state.travelMode).toLowerCase())}</span>`.
  - `src/Recs.Api/wwwroot/styles.css` lines 498–505 declares `.badge { ... text-transform: uppercase; letter-spacing: 0.03em; }` with identical specificity `(0, 1, 0)` 174 lines *after* `.travel-badge`, overriding `.travel-badge`'s `text-transform: none` at runtime.
  - All other non-type metadata badge modifiers (`.badge-category`, `.badge-source`, `.badge-verified`, `.badge-official`, `.badge-recurring`, `.badge-unverified`, `.badge-distance`) live at lines 510–516 immediately *after* `.badge`, where their `text-transform: none` takes effect.
- Owner: `src/Recs.Api/wwwroot/styles.css`
- Scope and affected surfaces: Every recommendation card in the For You tab (`#recsGrid`) that includes a travel-time estimate (`meta.estimatedTravelMinutes != null`).
- Uncertainty: None — equal specificity `(0, 1, 0)` and source order (line 324 before line 498) deterministically cause `.badge` to override `.travel-badge`'s `text-transform`.

## Design decision

Move the `.travel-badge` rule block from `src/Recs.Api/wwwroot/styles.css` lines 324–328 into the badge modifier block immediately after `.badge` (lines 507–516, alongside `.badge-distance`). Placing `.travel-badge` with its sibling badge modifiers fixes the cascade order cleanly without raising selector specificity or changing any HTML/JS markup.

## Reuse

- Existing `.badge` base primitive (`src/Recs.Api/wwwroot/styles.css` lines 498–505)
- Existing `.travel-badge` declaration (`background: #dcfce7; color: #166534; text-transform: none;`)
- Exemplar: `.badge-distance` (`src/Recs.Api/wwwroot/styles.css` line 516) and `.badge-verified` (line 512), which sit directly below `.badge` and override `text-transform` to `none` via source order

No new class, token, or primitive is required.

## Changes

1. `src/Recs.Api/wwwroot/styles.css` (lines 324–328 and lines 507–516)
   - Change: Remove `.travel-badge { background: #dcfce7; color: #166534; text-transform: none; }` from lines 324–328 and place it in the badge modifier group after `.badge` (directly before `.badge-distance` at line 516):
     ```css
     .travel-badge { background: #dcfce7; color: #166534; text-transform: none; }
     ```
   - Preserve: Exact `.travel-badge` colors (`#dcfce7` background, `#166534` text), `.badge` base padding/radius/font-size/weight, uppercase styling on type badges (`.badge-event`, `.badge-activity`, `.badge-restaurant`), and `margin-left: auto` on `.badge-distance`.
   - Verify: In DevTools Computed styles for `.badge.travel-badge`, `text-transform` resolves to `none`, and recommendation cards render `~12 min drive`, `~18 min walk`, and `~15 min bus` in natural lowercase alongside `3.4 km`.

## Scope

- Inherit: All `.badge.travel-badge` elements rendered by `buildItemCard` (`src/Recs.Api/wwwroot/app.js` line 265) across `Drive`, `Walk`, and `Bus` travel modes.
- Verify: Adjacent badges in `.card-badges` (`.badge-event`, `.badge-activity`, `.badge-restaurant`, `.badge-category`, `.badge-source`, `.badge-verified`, `.badge-distance`) retain their existing colors, alignment, and casing.
- Exclude: Changes to `app.js`, travel-time calculation logic, or badge color palette.

## Validation

- Product: Load recommendations in the For You tab and toggle `Drive`, `Walk`, and `Bus` travel modes; verify travel-time badges show natural lowercase (`~X min drive`, `~X min walk`, `~X min bus`) matching the adjacent `X km` distance badge.
- Interface: Inspect cards at desktop (`1280px`) and mobile (`375px`) widths across all three travel modes, ensuring `.card-badges` wraps cleanly and `.badge-distance` stays right-aligned via `margin-left: auto`.
- System: Confirm only one `.travel-badge` rule exists in `styles.css`, co-located with the other badge modifiers after `.badge`.
- Repository: `dotnet test -c Release` → all tests pass with 0 warnings and 0 errors (and manual browser check at `/` when running `dotnet run --project src/Recs.Api`).

## Stop conditions

- Stop if `.travel-badge` is renamed or split across additional stylesheets, or if `.badge` is moved below line 516.

## Design documentation

- After acceptance and validation: None (no `DESIGN.md` or surface-local design documentation exists in this repository).
