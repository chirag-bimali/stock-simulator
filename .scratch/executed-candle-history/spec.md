# Executed candle history navigation

## Goal

Let investors inspect actual executed-trade candles when the selected recent window is empty, while leaving synthetic demo history independent.

## Contract

- Keep `GET /api/market/stocks/{id}/candles` and its list response, live-follow behavior, limits, and semantics unchanged.
- Add a backward-compatible read-only candle-history endpoint accepting a supported interval, a bounded slot count (1–1200), and an exclusive UTC-aligned `before` boundary. Return `{ startUtc, endUtc, candles, previousTradeBucketUtc }` for `[startUtc,endUtc)`; never return a future execution. Reject invalid, unaligned, overflowing cursors and missing stocks. `previousTradeBucketUtc` is the latest actual same-stock trade bucket before `startUtc`; null means no prior trade before this range. Do not add schema/index/migration changes.
- Render executed history as a fixed time-slot viewport, not a row-index viewport: preserve empty gaps and permit pan/keyboard/wheel/touch through them. Keep the plot mounted and empty-safe, retain current height, toolbar, price-scale controls, appearance, and initial live-follow/latest-price presentation. Keep the synthetic path separate.
- In a fully empty executed range, show “No executed trades in this time range.” and a native accessible “Show earlier trades” action. The action jumps once to `previousTradeBucketUtc`, not through repeated page scans. Show the historical range in NPT and “Back to live.”
- Separate bounded historical cache from live tail. Coalesce requests; abort/ignore stale responses on stock/source/interval/range changes; prevent duplicates and backfill/render loops. On failures keep a valid chart and offer retry; distinguish exhausted history from errors. Return focus to the plot when the action disappears.

## Verification

- Deterministic Dec 22 empty 1m and 5m ranges with Dec 18 executed trades: pan through blank time and jump once to the prior execution; no synthetic/demo request.
- Verify exact exclusive boundaries, no duplicate page edge, actual blank gaps, same-stock predecessor isolation, never-traded/exhaustion, invalid cursors, stale response, failure/retry, and back-to-live.
- Preserve synthetic navigation, live following, price scale, touch gestures, and current layout.
- Run non-DB tests/builds only. Do not run PostgreSQL-writing `MarketReads` tests; report DB integration as untested.
