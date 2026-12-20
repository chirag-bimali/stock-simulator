# 01 — Implement guarded HGEN pilot backend and tests

Status: ready-for-agent

## Scope

Implement the approved HGEN one-month pilot backend under `backend/src/StockExchange.HgenPilot/`, the guarded entrypoint `backend/hgen-pilot/run.sh`, and capped TDD tests under `backend/tests/HgenPilot/` plus `backend/hgen-pilot/test.sh`.

Sole writer boundary: backend files except `backend/hgen-pilot/guard.sh` (owned by another developer) and this `.scratch/hgen-pilot/` ticket/spec.

## Guard contract (for guard.sh owner)

`guard.sh` must run the pilot inside the aggregate systemd user unit with `CPUQuota=50%`, `MemoryMax=1536M`, `TasksMax=64`, `DOTNET_PROCESSOR_COUNT=1`, passing `HGEN_ROOT` and `TMPDIR` and invoking:

```bash
HGEN_ROOT=/absolute/private/persistent/dir TMPDIR=/absolute/private/tmp bash backend/hgen-pilot/run.sh
```

`run.sh` independently re-verifies the cgroup files (`cpu.max` quota/period <= 0.5, `memory.max` <= 1610612736, `pids.max` <= 64), private root under `TMPDIR`, workload path symlink containment, and single-writer lock; it sets the internal `HGEN_GUARDED=1` marker only after all checks for the CLI. It never launches PostgreSQL outside that environment; it stops only a private cluster started successfully by the current invocation after verifying its PID, keeping durable files under `HGEN_ROOT`.

Fixed plan defaults independent of systemd env: base date `2023-12-19`, seed `20240101`; no overrides are required. Pilot starts with 600 investors, runs the IPO only for those 600, trades January 2024, and processes gradual NEW registrations/deposits chronologically toward 1000 through 2026-12-19 with no prehistory/future dates. Verified Jan 2024 evidence: Jan 1, Jan 11, Jan 30 traded; only Jan 15 closed (Maghe Sankranti); no invented closures.

## Implementation notes

- Add async-flow scoped `BusinessClock` opt-in in Domain (`Enter(utcNow, signupBonus, botHoldings)`), used by Account/Wallet/Ipo/Trading/Market services and entity defaults. Default path remains `DateTime.UtcNow` and normal signup bonus/bot holdings.
- `AppDbContext.InTransactionAsync` joins `Database.CurrentTransaction` when called inside a pilot/checkpoint transaction.
- Private pilot DB uses `EnsureCreatedAsync` only (no `DatabaseSeeder`); calendar encodes only the evidence-verified Jan 15 2024 Maghe Sankranti closure (Jan 1/11/30 traded).
- Checkpoints/action log live in the same private DB and commit atomically with each deterministic batch; `ChangeTracker.Clear()` after each batch for bounded memory.
- Verification replays persisted cash/reserve events against every ledger row and compares `MarketService.GetCandlesAsync(86400)` against independently aggregated persisted trades.

## Comments

- Implemented `BusinessClock` scoped opt-in in Domain and wired Account/Wallet/Ipo/Trading/Market services plus entity defaults. Default UTC, signup bonus, public password hashing and bot-holding behavior are unchanged; `AppDbContext.InTransactionAsync` joins an existing outer transaction.
- Implemented `StockExchange.HgenPilot` runner/store/calendar/strategy/verifier/exporter and CLI. `run.sh` re-verifies a `.service` cgroup (`cpu.max <= 0.5`, `memory.max <= 1536 MiB`, `pids.max <= 64`), private root under `TMPDIR`, single-writer flock, exclusive durable private PostgreSQL socket under `HGEN_ROOT` with `listen_addresses=''`, Unix-socket check, no seeder, and stops PostgreSQL on exit.
- Red/green evidence from capped `systemd-run --user ... CPUQuota=50% MemoryMax=1536M TasksMax=64` runs (`backend/hgen-pilot/test.sh`):
  - Cycle 1 red: missing `BusinessClock` types (19 compile errors); green after clock/service/transaction changes.
  - Cycle 2 red: missing `PilotPlan`/calendar/strategy types; green after implementation.
  - Cycle 3 red: verifier caught checkpoint-stage and existing market-order partial-fill status semantics; fixed and green, including byte-identical exports after interrupt/resume and transactional rollback.
  - Final run: all `clock-*`, `calendar-and-plan`, `full pilot, audits, exports and identical resume`, `transactional rollback`, and `run.sh` fail-closed checks pass; peak ~343 MB.
- Scope correction (supersedes earlier prehistory design): pilot starts 2023-12-19 with 600 investors only, IPO runs for those 600, January 2024 trades, and gradual NEW registrations/recurring deposits proceed chronologically toward 1000 through 2026-12-19 with no prehistory/future dates. Fixed defaults in `run.sh`/CLI: date `2023-12-19`, seed `20240101`; obsolete env override hooks/docs removed.
- Verified Jan 2024 NEPSE dates from reporting: Jan 1, Jan 11, Jan 30 traded; Jan 15 closed (Maghe Sankranti); Jan 12 was Friday (no invented closures). Calendar now encodes only Jan 15.
- run.sh review fixes: cleanup stops only a private cluster started by this invocation after matching `postmaster.pid` PID and `/proc/<pid>/cmdline` to `pgdata`; existing-server refusal leaves it running. All workload paths (`pgdata`, `s`, `exports`, `dotnet-home`, `postgres.log`, `run.lock`) reject symlinks/escapes before any write/chmod/lock/start.
- Red/green evidence for correction: red had 22 compile errors for missing corrected plan API; after implementation integration initially failed only missing trades on 5 small-plan days, fixed by cycling daily seeded participants/spreads and re-ran green. Final capped run: all clock/calendar/integration/rollback tests plus run.sh fail-closed, existing-server-untouched, and symlink/external-target-untouched regressions PASS (peak ~319 MB).
- Existing `backend/tests/MarketReads/run.sh` passes under the same capped unit (all settlement and candle checks, including sibling deep-candle changes preserved).
- QA correction (backlog fix after initial implementation): `PilotPlan` no longer schedules registration/deposit batches across three years. All business events are now strictly before **Feb 1 2024 00:00 NPT (2024-01-31 18:15 UTC)**; the 2026-12-19 three-year horizon remains only as the divisor for gradual-entrant spacing. Production defaults register 600 initial + 16 gradual = 616 investors (618 accounts including company/officer), not 1000; later seeds/batches are excluded before normalization and batching.
  - `PilotPlan.PlanVersion` bumped to `hgen-pilot-v3`; plan hash input now includes the cutoff date. Default plan hash: `3398833f8d1e54012663ba68e0f1526eb5052311517f722b66617220583e084c`. `VerificationClockUtc` now stays before the cutoff (`2024-01-31 18:14 UTC`).
  - `PilotVerifier` expects users from plan registration events (not target investors), adds `plan-events-before-cutoff`, and checks persisted user/deposit/ledger/application/order/trade/price-point/news/action/IPO/checkpoint/stock timestamps are inside `[2023-12-19 00:00 UTC, 2024-02-01 00:00 NPT)`.
  - `PilotExporter.WriteAtomicAsync` now writes to a random-name `FileMode.CreateNew` temp then renames; predictable `.tmp` symlinks are never followed. Summary exports `businessCutoffUtc`, `registrationEndUtc` at cutoff, and `scheduleHorizonUtc` for the divisor-only horizon.
  - Tests updated: production plan expects 616 investors / 16 gradual entrants and no events at/after cutoff; small scaled plan expects 8 investors / 10 accounts with no later registrations; integration replaces the old "gradual entrants continue after January 2024" assertion with cutoff/no-later-events and exact deposit/user checks; sentinel regression pre-plants `exports/summary.json.tmp` → external sentinel and verifies it stays untouched while `summary.json` is a regular file.
  - Red/green evidence via `backend/hgen-pilot/test.sh` under verified `CPUQuota=50% MemoryMax=1536M TasksMax=64 DOTNET_PROCESSOR_COUNT=1` (load1<=3, available RAM>=3.5 GiB):
    - Cycle 1 red: `calendar-and-plan` failed `plan version bumped for Feb 1 2024 cutoff`; `pilot-integration` failed `missing required verification checks` (old plan/verifier still 1000-target/3-year).
    - Cycle 1 green (after plan/verifier/exporter-summary changes): calendar, full pilot/audits/exports/resume, transactional rollback, and run.sh checks all PASS; reported `planVersion=hgen-pilot-v3 planHash=3398833f8d1e54012663ba68e0f1526eb5052311517f722b66617220583e084c`; memory peak ~344.9M.
    - Cycle 2 red: sentinel regression failed `export followed predictable .tmp symlink and overwrote external sentinel`.
    - Cycle 2 final green (after random exclusive temp fix): all tests and run.sh checks PASS, memory peak ~329.5M; no full pilot/production/live access or commits performed.
