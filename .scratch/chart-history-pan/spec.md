# Continuous synthetic chart-history navigation

## Authorization and scope

The user approved automatic history loading while panning after Developer/Architect diagnosis and Designer recommendation. Implement the shown opt-in synthetic chart only. Retain Older/Newer as optional accessible controls, with continuous panning as the primary behavior. This approval does not authorize deployment, executed-history backend pagination, or any disposition of the earlier clock/receipt release-scope question.

Preserve the current light design, horizontal/vertical scaling, indicators, live executed-feed polling and HGEN executed-only restriction. No backend changes, live trades, shared database operations, deployments, commits/pushes or unrelated refactoring. The current branch is development; unrelated dirty backend/hgen-pilot scripts/data must remain untouched. Developer is the sole source writer; Orchestrator owns this spec and issue log.

## Approved architecture

- Use the existing synthetic API and chart. Session identity includes stock ID, normalized symbol, interval, synthetic source, initial latest/date-jump cursor and reset generation. Pan/zoom/Older/Newer are navigation, not session resets. Pin publication version/startUtc/endUtc from the first response and reject mismatched publication pages.
- Send plot signed pan and Shift+arrow plus Older/Newer through one operation; buttons move one visible window. Record direction before clamping. Prefetch within an explicit small edge margin, including equality/clamped drag. Initial mount requests one page; hovering/rendering must not walk history automatically. Outward zoom still fills viewport plus indicator warmup.
- Pin the synthetic right edge to a real bucket timestamp even at the newest cached candle. Loading/prepending/appending alone must not move the viewport, zoom or manual price scale. Bound any unconsumed clamped input, apply it once after data arrives, and cancel it on reversal or session change.
- Older requests use the oldest intact page nextBefore; after trimming a page use the first retained start as exclusive before. For newer requests after newest bucket T, interval s and limit L<=300, use before=min(publication endUtc, T+(L+1)*s), keeping only starts newer than T. A date-jump entry is not a permanent newer-navigation ceiling.
- Bound memory, not travel: one sorted contiguous cache of at most 1500 unique candles. Protect the visible window and up to 60 preceding closes; trim/split only opposite offscreen data. At 1200 visible candles whole-page eviction can remove needed data, so do not simply evict indivisible 300-row pages. Reload evicted regions on reverse navigation. Indicators are computed before viewport slicing; natural warmup gaps at the true floor stay gaps.
- One active request per session; coalesce gestures and validate generation/query/direction before applying result or pending movement. Abort obsolete requests. Latch timeout/HTTP/publication/non-progress interior errors; do not loop on rendering or repeated drag. Retain plot, show directional loading/error, and provide explicit exact-query Retry or reload on publication change.
- Show true start/end only when the viewport reaches the publication boundary, not because of cache eviction or request failure. Preserve pre-listing simulated-data disclosure, normal vertical page scrolling, existing wheel zoom and touch semantics.

## Allowed implementation files

frontend/src/features/investor/market/chart/history.ts, useHistoryPage.ts, MarketChart.tsx; viewport.ts only for synthetic-specific helpers. Plot.tsx already emits signed drag/keyboard steps; avoid changing unrelated gestures. Focused frontend tests may be added/updated. Keep all other code unchanged unless a concrete necessity is raised to Orchestrator.

## Acceptance and evidence

1. A red regression reproduces default-72-candle dragging/Shift+Left toward earlier dates without Older or zooming. A request fires before/at the edge and continued pan reveals earlier timestamps. Delay response to distinguish requested movement from unsolicited viewport jumping.
2. Traverse beyond five pages and back through evicted regions at default and maximum zoom; no missing/duplicate buckets, unbounded cache, visible-data eviction, lost warmup or false boundary.
3. Test NPT date jump, partial publication buckets, loaded-only movement, optional Older/Newer keyboard controls, true boundary feedback and no out-of-range requests.
4. Test 503, timeout, non-progress, reversal and late completion after stock/interval/source/date changes. No request storm/stale mutation; plot remains visible, Retry uses the exact failed query. Arm old anchored-retry browser fixture failures before pan now that pan can initiate loading.
5. Keep existing live-feed/HGEN/scaling regressions green: no demo requests while live or for HGEN; executed polling/budgets unchanged.
6. Execute frontend node --test tests/*.test.mjs, npm run build, npm run lint, plus chart-browser, chart-interaction-browser and market-browser with the known Chrome binary. Record actual outputs, limitations, changed-file hashes and a frozen local handoff for independent Reviewer/QA/Designer checks. Do not equate implementation checks with independent acceptance.
