# Python investors — isolated review and rehearsal

**Offline verification only; activation is not approved.** Each worker funds one dedicated simulator investor, applies to open IPOs through the ordinary investor endpoint, and trades limit orders. The checks below use test fixtures; they do not establish that a particular Compose project or database is safe to use.

## Offline review (no credentials or running exchange required)

From the repository root, with Python 3.11+ on Linux and Docker Compose:

```sh
python3 -B -m unittest discover -s market_bots/tests -v
python3 -B -m market_bots.worker --check --config market_bots/example.json maker-a
mkdir -p market_bots/local
python3 -B -m market_bots.fleet market_bots/example.json > market_bots/local/overlay.json
docker compose --env-file ops/compose/.env.example -f compose.yaml -f market_bots/local/overlay.json --profile python-market-bots config --quiet
docker compose --env-file ops/compose/.env.example -f compose.yaml -f market_bots/local/overlay.json config --services
```

The last command should show only `db`, `api`, and `web`. Add `--profile python-market-bots` before `config --services` to see the five example services. `config` only renders the model. The generator emits JSON (valid YAML); no YAML library or Docker access is needed to generate it. No change to the base Compose file, API, database or built-in bot workers is required.

## Preparing a future, separately approved disposable rehearsal

1. Select **only** a private simulator Compose project with its own API and disposable DB as described in `docs/COMPOSE_DEPLOYMENT.md`. Verify its identity independently. Never attach these services or their volumes to an existing deployment. The worker's only HTTP destination is `api:5080`; it cannot identify an incorrectly selected database behind that alias. There is no host override, proxy support, redirect following, registration, provider checkout, or privileged endpoint.
2. Start from `example.json` in `market_bots/local/`. Each worker needs the expected numeric `id` and exact lowercase `email` of an **existing dedicated ordinary Investor** (`isBot=false`); never use a human, seeded legacy bot, or expansion participant. Names/IDs/emails are unique. No other writer or other Compose project may use the same accounts. The example identities are placeholders. Login and `/api/auth/me` are checked; every mutation checks `/me` again. The backend does not enforce an immutable role across the subsequent request.
3. Prepare one password file per worker: `market_bots/local/secrets/<name>` (password only), and a `market_bots/local/control/` directory. On Linux, grant only the operator and container UID/GID 10001 the necessary access. Compose file-backed secrets may retain **host** ownership/mode. Verify readability under the container UID without printing the secret. Never put passwords in JSON, arguments, environment, images or logs. `local/` is excluded from Git and build contexts.
4. Generate the overlay from the **actual** local config, always passing repository-root `compose.yaml` as the first `-f`. Only the API joins both networks. Workers get a private per-investor state volume, the shared IPO-plan directory, their own password, and read-only config/control. The `bot-api` network is internal; no DB, host port, engine socket or host networking is assigned to workers. The profile is opt-in. Applying the overlay can recreate the API because its networks change. Plan that separately; never apply it just to validate the file.
5. In a separately approved rehearsal, QA should build the one `market_bots/Dockerfile` image, check its runtime UID and empty-volume ownership, and validate password mounts and isolation. Start only in the independently approved project, initially with `STOP` present. Verify target, roles and drain behavior before enabling a worker. No image build, `up`, provisioning or credentialed request is part of the offline review above.

## Settings and durable state

All money settings use whole virtual rupees, quantities use whole shares, and timings use seconds. `defaults` apply to all workers; a worker may override them. The generator and worker use the same validation (`fleet.py`). Changes require regeneration/recreation; never run two configs simultaneously for one account.

| Setting | Meaning |
| --- | --- |
| `initial_deposit` | One mock `BankTransfer`, in addition to the account's existing simulation balance. |
| `topup`, `max_topups` | Optional fixed amount and lifetime count when spendable balance falls below `reserve`. Both zero disables top-ups. The journal stores the exact amount and idempotency key before each POST. |
| `reserve` | Unspent cash floor for purchases. Buying power is the wallet balance, already net of open buy orders and IPO payments. |
| `max_position`, `order_shares`, `order_value`, `max_orders` | Per-stock share ceiling including unfilled buys; per-order share/notional ceilings; account-wide open order count. Sells are limited to owned shares minus unfilled sells. Manual open orders count toward limits but are never adopted. |
| `max_loss` | Latching loss threshold below the deposit-adjusted high-water equity, not a per-tick wallet threshold. Equity adds marked holdings, unfilled bid reservations and open IPO payments. A deposit-history gap blocks risk decisions. |
| `interval`, `order_ttl` | Tick delay and age at which a confirmed managed quote is cancelled. One mutation per tick, then a new snapshot. Symbols rotate. |
| `snapshot_age`, `price_age` | Maximum response/snapshot age and last eligible price observation age. An illiquid listing with no recent history may remain unquoted. HTTP reads do not constitute an atomic exchange snapshot or a post-only matching guarantee. |
| `strategy` | `maker` skews quotes lower with inventory and widens with volatility/book spread. No naked asks. `long-term` accumulates at/below the recent average; `trend` follows it; `bargain` trades deviations; `occasional` usually abstains. All submit limit orders only. |
| `maker_percent`, `regular_percent`, `ipo_shares` | IPO **request** budgets, not grants. The plan floors each cohort's percentage of supply (defaults 20/30), divides whole shares among its eligible accounts, rotates the remainder by IPO ID, and clamps by individual limits. Nothing redistributes unused seats. `ipo_shares: 0` opts out. |

Each eligible tick considers all open offerings before choosing one. An application is limited by the frozen seat, current per-account cap and cash above reserve. A deposit, an application attempt (even if forbidden), and a trade cannot occur in the same tick. The next tick reads the investor's `mySharesRequested` before submitting: a lost response does not trigger a blind retry. Only a 403 from the application endpoint records that offering as forbidden for this investor. The worker does not seek a different role or submit an allotment.

`/state/journal.json` is account-bound, exclusively locked and atomically replaced. `/plans/ipo-<id>.json` is an immutable-by-protocol local file containing the IPO identity and all numeric investor quotas, no passwords or balances. Concurrent publishers use a first-writer hard link; later configs cannot replace the winning roster for that IPO. New participants have zero seat for an already-frozen IPO. Use local Linux volumes with working advisory locks, hard links and fsync. Keep the volumes together with the same simulation for its lifetime; never delete, copy across simulations, reset, or restore only one as a way to resume. Workers trust other workers on the plan volume. This is not a boundary between adversarial tenants.

## Stop and investigate

**Bank transfers:** `WalletService.DepositAsync` locks the investor wallet. Replaying a nonblank key with the same amount returns its original deposit; a different amount for that key returns 409. This is the backend's guarantee, not an inference from the wallet balance. A timed-out request retains the same key and amount on restart. A malformed persisted intent (including wrong method, account or sequence) is not sent. Before recording success, the worker requires a completed BankTransfer receipt newer than the pre-request deposit ID and verifies its ID, amount and reference in the investor's own wallet. A malformed or mismatched response or a key conflict leaves the intent in place and latches `funding_stop` across restart. Keep STOP set and reconcile the deposit and ledger under operator review; never generate a replacement key. A pending intent from an older revision without its pre-request ID also requires review.

Create `market_bots/local/control/STOP` for the whole fleet, or `STOP-<name>` for one investor. Leave workers running until all **confirmed managed** open orders have drained. A stop cannot retract an in-flight POST, filled shares, an IPO application or an existing deposit. Stopping containers alone does not cancel resting orders. An unavailable API makes cancellation impossible until service returns.

A missing/malformed order receipt or a crash after the persisted intent leaves `pending` in the journal. **Do not retry** that order, guess an ID from history, or clear the volume. The worker drains only IDs it can prove it owns and does not place new orders, top up, or infer rejection from absence in open orders. Keep STOP set, retain state, and reconcile the dedicated account's orders, trades and wallet with the intent under operator review. Loss stops also latch across restarts. Recovery from ambiguity or a loss stop is intentionally not automated.

**QA scenario:** In an isolated fixture, let a maker post a bid, drop the HTTP response after the server accepts it, fill it, then restart. Verify the journal still has the intent, there is no second POST despite the empty open-order list, and a manual order is not cancelled. Follow with the separate IPO scenario: two open offerings, one restricted to expansion participants; the funded ordinary investor must respect the rejection and still consider the other offering without exceeding its frozen quota.
