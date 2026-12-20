# Synthetic demo history (v1)

This is illustrative chart data, not market activity. Only the demo endpoint reads it. Quotes, orders, fills, wallets, positions, price points and the live `/candles` route never read or write this schema.

## Run deliberately

After the exchange schema exists, run against an explicitly authorized demo database:

```sh
psql -X --dbname="$DEMO_DATABASE" -f backend/demo-history/backfill.sql
```

Supply the database target explicitly; do not use the running exchange. `schema.sql` is separately applicable and additive. The backfill includes it. Do not wrap the backfill in a transaction. The database role needs schema creation/ownership or appropriate chart-schema permissions, and `SELECT`/`REFERENCES` on `public."Stocks"`; the reader needs `USAGE` on `demo_history` and `SELECT` on the chart tables and stocks. Neither requires write access to exchange tables. No worker, API request, build or application startup triggers generation.

The default exclusive end is the current UTC minute boundary. For reproducible demos supply e.g. `-v end_utc=2025-03-01T00:00:00Z`. The inclusive start is exactly two calendar years earlier (can include leap day). Each active listing gets the whole illustrative window, **including before it was actually listed**. `listedAt` is the real listing timestamp. Re-run after new stocks list, or to advance the window; advancing costs only the new minutes plus pruning expired rows. Rewinding an existing publication is rejected. Run with the same PostgreSQL major version to reproduce the seeded price noise. The first generation freezes the stock's price as the scale for that stock; later price changes do not rewrite history.

The minute and derived daily tables both use the primary key `(stock_id, at)`. Complete UTC days are rolled up during generation; a daily page reads at most 300 daily rows plus minute data for any partial edge days. Each transaction writes at most seven days of minutes for one stock. A session advisory lock serializes generators. Completed chunks are durable; retries safely skip conflicts. The coverage pointer moves only after a listing is complete, then expired rows are pruned in chunks. Readers use one repeatable-read snapshot. On interruption the previous window remains available (or the listing remains unpublished); rerun the command. Do not modify chart tables manually.

## Read contract

`GET /api/market/stocks/{id}/demo-candles?seconds=60&limit=300&before=2025-03-01T00:00:00Z`

- Anonymous. `seconds`: 60 (default), 300, 900, 1800, 3600, 14400, 86400. `limit`: 1–300 (default 300). 30s is available only through the separate real-trade route.
- Success: `{candles: Candle[], source: "Synthetic demo history", startUtc, endUtc, nextBefore, version: "v1", listedAt}`. Timestamps are ISO UTC; only `nextBefore` is nullable. Start/end describe the entire publication, not this page. End is exclusive. Version identifies the generation algorithm.
- Candles retain the live DTO: `{startedAt, open, high, low, close, volume}`. Latest page first, bars ascending within each page. All buckets are aligned to the UTC epoch. Edge buckets contain only minutes inside the published coverage. Open/close are first/last; high/low are extrema; volume sums the simulated minute volumes.
- Pass `nextBefore` unchanged (URL-encoded) as `before` to prepend older bars, stopping at `null`. The cursor is exclusive on **bucket start**; a non-aligned cursor never truncates the bucket. An exhausted range yields an empty array, not duplicate candles. Unsupported input: 400. Unknown/inactive listing: 404 with schema installed. Uninstalled schema or not-yet-published listing: 503. Do not substitute fictitious 30s candles or executed trades.

## QA

From the repository root: `DOTNET=$HOME/.dotnet/dotnet bash backend/tests/DemoHistory/run.sh` (`TMPDIR` must be a writable, short local path). Requires PostgreSQL 18 tools, .NET 8 and a non-root user. The harness creates and removes its own Unix-socket cluster, initializes the EF schema, and serves requests only on an ephemeral loopback port without starting exchange workers. No application database configuration is used.

### Isolated verification result

Fixed window `[2023-03-01T00:00Z, 2025-03-01T00:00Z)` (includes leap day):

| Demo listing | Minute candles | Simulated volume |
|---|---:|---:|
| HIDCL | 1,052,640 | 158,537,839 |
| NABIL | 1,052,640 | 158,530,122 |
| NHPC | 1,052,640 | 158,443,152 |
| NTC | 1,052,640 | 158,498,366 |
| SHIVM | 1,052,640 | 158,547,277 |
| LATER (new listing) | 1,052,640 | 158,516,046 |
| **Total** | **6,315,840** | **951,072,802** |

Inactive control: zero rows. The fixture forced an interruption after 10,080 staged minutes; the endpoint returned 503, and regenerating the first day reproduced it byte-for-byte. The public-schema data dump, including seeded balance, order, holding, ledger, trade and price point, was unchanged across generation, retries and a one-minute rolling refresh.

All seven intervals passed real HTTP and independent OHLCV aggregation checks. A 300-bar page took 40, 17, 21, 35, 42, 196 and 14 ms respectively for 1m, 5m, 15m, 30m, 1h, 4h and 1d in one local run; these are observations, not production latency guarantees.
