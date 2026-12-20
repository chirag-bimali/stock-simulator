# HGEN one-month pilot

Status: ready-for-agent

## Goal

Run a single-writer, checkpointed, deterministic historical pilot for **Himalayan Green Energy (HGEN)** inside the aggregate guarded systemd user unit. Normal UTC behaviour of the exchange stays unchanged; the pilot opts into a scoped business clock and a private PostgreSQL socket database under `HGEN_ROOT`.

## Approved scope

- Backend only (plus this tracker ticket); `backend/hgen-pilot/guard.sh` is owned by another developer.
- `backend/hgen-pilot/run.sh` runs only inside the guarded unit, verifies `cpu.max <= 0.5` core and `memory.max <= 1536 MiB`, and refuses to launch outside the guard.
- Private durable PostgreSQL cluster + Unix socket only under `HGEN_ROOT`; no TCP, no demo seeds, no hosted bots, no live credentials/config.
- Resumable checkpoints with transactional deterministic actions; interrupt/resume tested.
- Business clock starts 2023-12-19 UTC with company, officer and 600 investors only, runs the IPO for those 600, trades the first full month (January 2024) in Nepal Sunday–Thursday 11:00–15:00 NPT excluding evidence-verified NEPSE closures, and plans gradual NEW registrations/recurring deposits using the three-year span only as divisor. **All business events stop before Feb 1 2024 00:00 NPT (2024-01-31 18:15 UTC)**; no later batches, expecting ~618 accounts (not 1000). No prehistory, no future dates, fixed date/seed defaults independent of systemd env.
- All users start at zero with no welcome funds and varied initial and periodic mock bank deposits through `WalletService`.
- Existing IPO flow (`IpoService` submit/approve-open/apply/allot) for HGEN: 20,000 shares at NPR 100, minimum 10 shares per application, oversubscribed, proportional allotment/refunds/listing, with no free `BotHoldings`.
- Diverse seeded investor strategies; logged seeded company/economic news influences order decisions only; all matching through `TradingService`.
- Verify every investor ledger/reserve, IPO proceeds/refunds, holdings, trade pairs, price points, and daily OHLCV from persisted trades through `MarketService`.
- Export auditable summary plus daily candles/trades for QA/user, written via random exclusive `CreateNew` temp files then rename (no predictable `.tmp` symlink overwrite).
- No full pilot run in this task, no commits.

## Acceptance checks

- `ClockAndCalendarTests`: normal default UTC/signup bonus unchanged; scoped business clock covers Account/Wallet/Ipo/Trading/Market and entity defaults; placement joins an outer transaction; Jan 2024 calendar matches evidence (Jan 1/11/30 traded, only Jan 15 closed).
- `PilotIntegrationTests`: scaled plan runs end-to-end with start-day 600-equivalent cohort/IPO, chronological no-prehistory/no-future cutoff-bounded timeline (all events before Feb 1 2024 NPT, no later batches), verifies ledger/reserves/IPO/holdings/trades/price points/OHLCV, exports files, rejects predictable `.tmp` symlink overwrite, and resumes identically after an interrupt/rollback.
- `run.sh` tests cover fail-closed guard/cgroup, fixed defaults, existing-server refusal without stopping it, and symlinked workload paths rejected before any write/chmod/start with external targets untouched.
- `backend/hgen-pilot/test.sh` executes build+tests only through `systemd-run --user --wait --pipe --collect -p CPUQuota=50% -p MemoryMax=1536M -p TasksMax=64` with `DOTNET_PROCESSOR_COUNT=1`; it fails rather than bypassing if unavailable.
