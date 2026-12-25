# Add time-anchored navigation for executed candle history

Status: resolved

Type: task

## Problem

When the recent live candle response is empty, `MarketChart` renders an empty-state block instead of `Plot`. The live feed is bounded and now-anchored, and its viewport is row-index based. An instrument with older trades therefore has no path from a blank current interval to its Dec 18 executed trades on Dec 22.

## Scope

Implement the executed-only history endpoint and empty-safe, time-anchored chart behavior described in [spec.md](../spec.md). Preserve legacy `/candles` semantics and isolate synthetic demo history. No database writes, schema/index/migration changes, live-server restarts, commits, pushes, or deploys.

## Acceptance checks

- Use fixed Dec 22/Dec 18 fixtures for empty 1m and 5m ranges; pan across gaps and use a single “Show earlier trades” jump to the nearest actual prior trade.
- Preserve `[start,end)` exclusivity, same-stock predecessor isolation, null/exhaustion, and cursor/stock validation.
- Coalesce or abort stale loads; distinguish failure/retry from exhaustion; return to live without stale historical data.
- Keep existing synthetic history, live tail, scale controls, gestures, and chart dimensions working.
- Run focused non-DB tests, frontend build/lint, and backend build as resources allow. Never run PostgreSQL-writing MarketReads tests.

## Comments

- Root cause traced to empty live `candles` causing `visible.length === 0`, which unmounts the SVG `Plot`; `pan()` then has no time slots or cursor to move through.
- Source baseline: `e947e8ae8927d06c168c9f959e1124ab22e03171`; all work is isolated in `/home/ubuntu/workspace/stock-playground-candidates/executed-history`.

## Answer

Added a read-only fixed-range executed-candle endpoint and time-slot chart navigation. The empty chart stays mounted; keyboard, touch-pointer, wheel and pan navigation work across empty time; a single predecessor action jumps to the actual older trade. Historical captions use NPT and provide Back to live. Synthetic history remains on its separate path. Stale requests are aborted/ignored and retries are available. Also fixed React StrictMode cleanup so the executed-history request manager can be reused after development effect replay.

Verification: frontend Node suite (88/88), isolated Chromium/Vite browser scenario (pass: empty 1m and 5m, keyboard/touch-pointer/wheel, one-step jumps, retry, focus, back-to-live, no synthetic requests/writes), and non-DB `CandleHistory` checks (10 pass). Frontend build and lint succeeded; API and `MarketReads` builds succeeded. `MarketReads` was build-only and not run, per authorization; PostgreSQL query/service integration remains untested.
