# Normalize executed candle timestamp matching

Status: resolved

Type: task

## Problem

The live and historical candle APIs can serialize the same UTC bucket as `2026-12-18T00:00:00Z`, while `createExecutedSlots` serializes it as `2026-12-18T00:00:00.000Z`. `Plot` keyed and looked up executed candle rows by the raw timestamp string, so valid candles were dropped from the fixed slots; price marks, price axis, and inspected values disappeared.

## Scope

Match executed candle rows and fixed viewport slots by their UTC instant. Preserve gaps, merge/dedupe behavior, and the synthetic chart path. No API contract or data changes.

## Acceptance checks

- Reproduce the real API timestamp formatting mismatch in Chromium with intercepted live and history fixtures before the fix; show the Dec 18–22 daily candles fail to render.
- Verify matched candle groups, price scale, populated hover on an actual daily candle, and null readout for a November gap.
- Verify duplicate live/history buckets render once and predecessor navigation at the correct bucket boundary for all seven UI intervals.
- Run frontend tests, build, lint, and isolated browser checks without writes to the running exchange.

## Comments

- Before the fix, the isolated Chromium test failed exactly: expected 5 Dec 18–22 candle groups, got 0. The focused Plot regression likewise failed with 0 groups instead of 1.
- The running GET response for NHPC (stock id 1) confirmed live and history timestamps use `...00Z`; the fixture uses those actual API values and formats.

## Answer

Changed the executed Plot join to key both candles and viewport slots by `Date.parse(...)`, preserving the fixed slot array and its empty gaps. Audited related paths: executed merge/deduplication already uses parsed instants; selected indexes come from generated slot strings; the executed-history anchor is parsed and re-emitted canonically; indicators consume ordered candle rows. Synthetic chart matching remains unchanged.

Verification: frontend Node suite 91/91; Chromium fixture passed all seven UI intervals, correct bucket-boundary jumps, one-render-per-duplicate daily bucket, Dec 20 hover values, November null slot, price axis, empty-range navigation/retry/back-to-live, and no demo requests or writes. `npm run build` passed. `npm run lint` passed with seven existing warnings outside this change. No backend files changed; PostgreSQL-writing tests were not run.
