# HGEN offline promotion importer

Operator-only, offline importer that copies the verified HGEN lifecycle-v4 simulation
from a private relational PostgreSQL copy into a target exchange database. It never
touches the stopped source cluster, the live app, `backend/hgen-pilot/`, or any pilot
exports/evidence. All code, tests and docs live under `backend/hgen-promotion/`.

## Source evidence (pinned)

- Plan: `hgen-pilot-v4`, plan hash
  `553623f7ba62e79192168d1cb00e6a30e5c85d8f8343513b18f0072d71c2e5de`
- Production `exports/summary.json` SHA-256
  `d563d05404a4e13b29d0140e6a025947d3ea231bccc99c76643ab90c6edf4ab6`
- Production totals verified from the export manifest and source relational rows:
  1000 investors + 2 inert non-investor identities (company issuer + officer) = 1002 users,
  600 IPO applications, 20,000 IPO/holding shares, 15,262 deposits NPR 576,163,000,
  49,628 ledger entries, ending imported cash NPR 574,163,000, 16,583 trades and
  16,583 price points, trade volume 43,756, 679 daily OHLCV candles matching exports
  exactly, final close NPR 181,734.29.
- Source evidence is read-only: all export file hashes and byte sizes are recorded in
  `hgen_promotion_evidence`; source files and the source database are never written.
  `summary.json` and every data file must match `summary.fileHashes`; the summary hash
  must match the pinned production hash (or an explicit `--expected-summary-sha256` in
  fixture tests).

## What is imported

- One HGEN `Stock`, one HGEN `Ipo`, 600 `IpoApplications`, 1002 `Users`, 15,262
  `Deposits`, 49,628 `LedgerEntries`, all closed `Orders`, 16,583 `Trades`,
  16,583 `PricePoints`, 663 `Holdings` (20,000 shares), and any `WatchlistItems`.
- All source IDs are remapped additively per table: `targetId = max(existing target id)
  + sourceId`; every FK/reference is remapped through the durable map:
  `Ipo.CompanyUserId`, `IpoApplications.IpoId/UserId`, `Deposits.UserId`,
  `Orders.UserId/StockId`, `Trades.StockId/BuyOrderId/SellOrderId/BuyerId/SellerId`,
  `Holdings.UserId/StockId`, `LedgerEntries.UserId`, `PricePoints.StockId`,
  `WatchlistItems.UserId/StockId`.
- Timestamps (UTC, microsecond precision), decimals, descriptions, references,
  statuses and nullable values are copied exactly from source relational rows.
- **Identity policy:** every imported user (including the inert issuer attribution and
  officer) is `Role = Investor` (2), `IsBot = false`, and gets the nonfunctional
  password sentinel `$2a$12$HgenImportDisabledSaltNonfunctionalSentinelNoLogin000`.
  Source password hashes are never selected, read, stored or copied. Original emails
  are preserved exactly, including investor `@hgen.pilot.invalid` addresses and the
  original `hgen.company@pilot.invalid` / `hgen.officer@pilot.invalid` attribution
  addresses. This importer does not modify the backend owner's reserved-suffix policy
  (`HgenPilotPolicy`); it keeps the original suffix as required.
- No welcome funds/grants are created. No open orders are imported; any source order
  with `Status = Open` aborts the import. Existing target rows are never updated,
  deleted or truncated.
- **Private-only news/actions:** all 17,407 source `NewsItems` and 76,064 lifecycle
  actions are copied into private provenance tables `hgen_promotion_news` and
  `hgen_promotion_actions` (with source row hashes). They are **not** inserted into the
  global `NewsItems` table and never become global market data.

## Durable provenance

Created atomically inside the import transaction (transactional DDL rolls back with
any failure):

- `hgen_promotion_runs`: importer version, plan version/hash, summary hash, source
  schema digest, source fingerprint, export manifest hash, source counts/totals,
  target-before counts, status, timestamp.
- `hgen_promotion_id_map`: `(entity, source_id) -> target_id` plus `row_sha256`
  (source-row hash; user hashes exclude password material).
- `hgen_promotion_evidence`: all eight export files with SHA-256 and byte size.
- `hgen_promotion_news` / `hgen_promotion_actions`: private news/action rows plus
  `row_sha256`.

All target tables are locked `IN EXCLUSIVE MODE` in a fixed order under
`pg_advisory_xact_lock` for the duration of one transaction. Identity/serial sequences
are advanced monotonically with `setval(... GREATEST(max("Id"), last_value), true)` so
subsequent app inserts never collide and are never rewound.

## Commands

Use only a private copy of the stopped source PostgreSQL 18 cluster (never the
original) and private, owner-only (`0700`) Unix socket directories owned by the current
user for both endpoints. The CLI/importer refuses TCP/live hosts, symlinked or
non-0700/non-owned socket directories, the retained original HGEN root
(`/home/ubuntu/hgen-state-BVDMWL0H/hgen-v4`), and known live target locations
(`stock_exchange` database, `/run/postgresql`, `/var/run/postgresql`,
`/var/lib/postgresql`). Operators rehearse on private clones with clone database names;
the actual `(endpoint, port, database)` pair must differ between source and target even
if usernames differ. `--profile production` (default) enforces the pinned summary hash
and exact production totals/company/final close.

### Safe dry-run (default, read-only; creates no tables/rows)

```bash
HGEN_PROMOTION_OPERATOR=1 dotnet run --project backend/hgen-promotion -- \
  --source-socket /absolute/private/source-clone/socket-0700-owned \
  --source-port 55432 --source-database hgen_pilot --source-user hgen \
  --target-socket /absolute/private/target-clone/socket-0700-owned \
  --target-port 55433 --target-database stock_exchange_clone --target-user stockapp \
  --exports /absolute/hgen-v4/exports
```

Pass explicit ports: `--source-port 55432` (the pinned source cluster port; use the
private copy's actual port if different) and `--target-port <actual-private-clone-target-port>`
(example `55433` above; never rely on the 5432 default).

Dry-run validates export checksums/file hashes, source and target schema, source
checkpoint/actions, production totals, ledger replay, order/position invariants, exact
source daily OHLCV vs `daily-candles.json`, provenance state, and collision gates. It
opens read-only transactions only and reports `dryRun: true`, `applied: false`.

### Apply (one atomic transaction)

Take and verify a target backup first, and **stop/quiesce all destination writers**
(API, bots, hosted services, other sessions) before apply. The importer takes
`LOCK TABLE ... IN EXCLUSIVE MODE` on the destination app tables, which blocks writes
(reads remain allowed) and uses a 10-second `lock_timeout`; a writer holding a
conflicting lock aborts/rolls back the import. Run inside the same resource caps used
for QA (`CPUQuota=25%`, `MemoryMax=768M`, `TasksMax=64`,
`DOTNET_PROCESSOR_COUNT=1`, with `load1 <= 3` and `MemAvailable >= 3.5 GiB`):

```bash
HGEN_PROMOTION_OPERATOR=1 HGEN_PROMOTION_CONFIRM=1 \
systemd-run --user --wait --pipe --collect \
  -p CPUQuota=25% -p MemoryMax=768M -p MemorySwapMax=0 -p TasksMax=64 \
  --property=Environment=DOTNET_PROCESSOR_COUNT=1 \
  --property=Environment=HGEN_PROMOTION_OPERATOR=1 \
  --property=Environment=HGEN_PROMOTION_CONFIRM=1 \
  /bin/bash -lc 'cd /home/ubuntu/workspace/stock-playground && dotnet run --project backend/hgen-promotion -- \
  --source-socket /absolute/private/source-clone/socket-0700-owned \
  --source-port 55432 --source-database hgen_pilot --source-user hgen \
  --target-socket /absolute/private/target-clone/socket-0700-owned \
  --target-port 55433 --target-database stock_exchange_clone --target-user stockapp \
  --exports /absolute/hgen-v4/exports --mode apply'
```

Use `--source-port 55432` for the pinned source cluster (or the actual port of the
private copy) and pass the **actual clone target port** via `--target-port` (example
`55433`; do not omit it or assume 5432).

Apply re-runs all preflight gates, then in one transaction: locks tables, checks
collisions, inserts remapped rows and provenance, advances sequences, verifies target
counts/totals/references/ledger replay/ending cash/OHLCV (with the provenance run in
its pre-commit `pending` state), marks the run `completed` and re-checks that state
atomically before commit. Any gate or verification failure rolls back everything
(including provenance DDL and the pending run).

**Sequence caveat:** `setval` is non-transactional in PostgreSQL. The importer advances
each target identity/serial sequence monotonically with
`setval(seq, GREATEST(max("Id"), last_value), true)` and never rewinds it. If an apply
rolls back after sequence advancement (or commit fails), rows/provenance roll back but
sequences may remain advanced, leaving gaps only (no duplicate IDs/collisions).
Sequences are discovered via `pg_get_serial_sequence`; destination writers must be
stopped during apply so no concurrent inserts race the remap or sequence update.

### Verified idempotent rerun

Run the same apply command again. If the source fingerprint, summary/plan hashes,
schema digest, export manifest and per-row source hashes still match, the importer
verifies provenance, target mapped-row existence (including mapped Holdings and
WatchlistItems rows), and **immutable imported target rows against source/remap**
(identities/emails/roles, trades, orders, deposits, ledger, applications, price points,
private news/actions, stock/IPO immutable columns, holding and watchlist ownership/stock
links). Mutable imported fields (wallet balance, holding quantity/average, stock
current/previous/tick price) and unmapped later live activity (new users, orders,
trades, deposits, ledger, price points, holdings, watchlists, global news) are never
reset or overwritten. Imported identities are inert and bots do not trade HGEN in this
deployment, so a missing or repointed mapped holding/watchlist row is treated as drift.
A verified rerun performs **no writes** and returns `noop: true`, `applied: false`,
`verificationPassed: true`. Source snapshot changes abort with `source-mismatch`;
tampered immutable target rows abort with `verification`.

## Gates and failure behavior

- **Endpoint/socket gate:** source and target must use absolute private Unix socket
  directories owned by the current user with owner-only mode `0700` and no symlink; TCP
  hosts are refused. The actual `(socket, port, database)` tuple must differ between
  source and target regardless of usernames/passwords. The retained original HGEN root
  (`/home/ubuntu/hgen-state-BVDMWL0H/hgen-v4`) and known live target locations
  (`stock_exchange` database, `/run/postgresql`, `/var/run/postgresql`,
  `/var/lib/postgresql`) are refused; use private clones.
- **Checksum/export gate:** missing/symlinked files, summary hash mismatch, any
  `summary.fileHashes` mismatch, malformed JSON, count/totals mismatch, or OHLCV
  mismatch aborts before any write.
- **Schema gate:** source and target app tables (and source
  `hgen_lifecycle_checkpoint` / `hgen_lifecycle_actions`) must have the exact expected
  columns and PostgreSQL types; any drift aborts before writes.
- **Source gate:** requires checkpoint `complete` for the pinned plan, durable
  `finalize:complete`, exact production counts/totals, no bots/Admin source users,
  1000 investors + 2 non-investors, valid references, zero open orders/zero reserves,
  ledger replay to wallets, and source OHLCV equal to export candles.
- **Collision gate:** aborts before writes if target already has any source user email
  or stock/IPO symbol matching after trim + case-insensitive normalization (existing
  rows are never merged/overwritten); also refuses mixed/partial/corrupt provenance or
  a different source snapshot for the same target. Source emails must also be unique
  after trim/case normalization.
- **Rollback gate:** all writes and provenance DDL are one transaction. Any error,
  verification failure, injected failure or lost connection rolls back; failed applies
  leave no imported rows and no provenance tables. There is no destructive delete/
  update rollback command; rolling back a committed import requires restoring the
  pre-apply backup.
- **Apply safety:** requires `HGEN_PROMOTION_OPERATOR=1` for any CLI run and
  `HGEN_PROMOTION_CONFIRM=1` for `--mode apply`; refuses identical source/target
  connections and non-Unix-socket paths.

## Tests

Focused fixture tests (small isolated cases: exact import, private-only news/actions,
identity transforms, additive IDs, no open orders, dry-run no-writes, endpoint/socket
safety, collision trim/case normalization, run-status pending-to-completed atomicity,
verification-failure rollback, rerun immutable-target drift detection across identities/
trades/orders/deposits/ledger/applications/pricepoints/private news+actions plus
holdings/watchlists ownership/stock/missing-row checks, verified rerun preserving later
activity including later orders/trades/ledger/holdings/watchlists and mutable quantity/
average changes, checksum/plan/schema/collision/rollback/open-order/rerun-mismatch
gates, CLI operator gates). Full production-size import is deferred to QA on a private
copy.

```bash
bash backend/hgen-promotion/test.sh
```

`test.sh` fails closed unless `systemd-run --user` is available, `load1 <= 3`, and
`MemAvailable >= 3.5 GiB`; it runs tests inside a transient unit capped at
`CPUQuota=25%`, `MemoryMax=768M`, `MemorySwapMax=0`, `TasksMax=64` with
`DOTNET_PROCESSOR_COUNT=1` using a disposable private-socket PostgreSQL cluster.

## QA handoff scenario

On a private copy (never the original stopped cluster), run the dry-run command against
the private source socket and a private clone target database (stop destination writers
before any apply). Confirm JSON reports `verificationPassed: true`, `dryRun: true`, the
production counts/totals above, and zero writes. Apply, verify 1002 users/600 apps/20k
shares/15,262 deposits/49,628 ledger/16,583 trades+pricepoints/43,756 volume/679 exact
daily OHLCV and final close 181,734.29, confirm `NewsItems` count unchanged and private
tables populated, then run apply again and confirm `noop: true` with unchanged row
counts. Finally simulate a small post-import target activity and rerun apply to confirm
it is untouched.
