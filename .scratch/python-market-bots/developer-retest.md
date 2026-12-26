# Developer retest — Python investor worker

Worktree: `/home/ubuntu/worktrees/stock-playground-python-market-bots`, branch `feature/python-market-bots`, HEAD `f228cf5125921b326fc09c2717d396efc2c8ef0e`. The implementation is uncommitted. Before editing, `sha256sum -c .scratch/python-market-bots/SHA256SUMS` verified the frozen `aed576a0ce5692dfef1c7595d4b4112732db0a3469803e58a2d7486718526809` candidate. The original independent `qa-offline-rehearsal.md` describes that candidate, not this retest.

## Reproduction and results

| Command (from the worktree root) | Result |
| --- | --- |
| `python3 -B -m unittest discover -s market_bots/tests -p test_worker.py -k ipo -v` on the frozen candidate | Both original failures reproduced: no IPO POST, so neither the reply loss nor the 403 occurred. Both passed immediately after the worker change. |
| `python3 -B -m unittest discover -s market_bots/tests -p test_worker.py -v` | 20 worker tests passed, including rejected/restarted funding, IPO reconciliation, and one financial mutation per tick. |
| `python3 -B -m unittest discover -s market_bots/tests -v` | 34 passed on Python 3.14.9. Synthetic data, isolated directories and an ephemeral loopback HTTP test fixture only. |
| `python3 -B -m unittest discover -s ops/compose/tests -p '*test.py' -v` | 2 passed. |
| `python3 -B -m market_bots.worker --check --config market_bots/example.json maker-a` | `maker-a: configuration valid`; no account or credential lookup. |
| `python3 -B -m market_bots.fleet market_bots/example.json \| docker compose --env-file ops/compose/.env.example -f compose.yaml -f - --profile python-market-bots config --quiet` | Compose v5.8.1 accepted the merged model. With `config --services`, only `db`, `api`, `web` by default; five additional workers with the profile. No containers started. |

## What the backend guarantees (source trace, not a live test)

- `InvestorController.Deposit` passes the authenticated investor ID to `WalletService.DepositAsync`. Under a wallet lock and in one transaction, `WalletService.cs:30–88` either returns the original deposit for that investor/key/amount, refuses a conflicting amount with 409, or creates one balance credit, deposit, ledger row and key binding. `AppDbContext.cs:119–122` defines the unique investor/key and deposit indices. A missing/blank key is **not** idempotent. `backend/tests/FictionalExpansion/DepositIdempotencyTests.cs` specifies the same behavior; that DB-backed test was inspected but not run here.
- The client now rejects an invalid saved method, key, counter or amount before sending. A transport timeout reuses the saved valid key and amount. A malformed, stale or mismatched receipt cannot advance the counter; the worker keeps the intent and persists a stop. A fresh own-wallet read must contain the same completed deposit ID, amount and reference. No duplicate-credit defect in the normal backend path is claimed.
- `IpoService.cs:183–198,221–277` supplies `mySharesRequested` per investor, locks the IPO and wallet, rejects restricted offerings and duplicate applications, then debits the application cost. The worker freezes seats for all open offerings, skips an existing request, and caps each new request by the frozen seat, current limits and spendable cash. Application 403s are remembered per offering; an identity-check 403 is not. Neither eligibility nor a frozen quota guarantees shares.

## Independent QA handoff

Start by verifying `sha256sum -c .scratch/python-market-bots/SHA256SUMS` and rerunning the worker tests. For one concrete acceptance case, use a disposable simulator with two ordinary open offerings and one upcoming: lose the first application response after acceptance, restart, and lower the remaining spendable cash. Verify no second debit for the first IPO, the second request fits the reserve, and the upcoming offering receives no request. Repeat with the first offering restricted: one forbidden attempt, then a later tick for the eligible one. Inspect actual deposit/ledger effects, receipt formats, container secret/state mount permissions and network isolation **only in a separately authorized disposable integration rehearsal**. No real credentials, exchange calls, DB writes, deployment, or commit were used here.
