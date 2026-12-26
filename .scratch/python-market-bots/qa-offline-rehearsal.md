# Offline Python market-bot QA — f228cf5125921b326fc09c2717d396efc2c8ef0e

## Scope and evidence

- Build: `feature/python-market-bots`, HEAD `f228cf5125921b326fc09c2717d396efc2c8ef0e`.
- Environment: Linux, Python 3.14.9; offline unit fixture and temporary directories. No live API, services, Docker daemon, shared DB, secrets, or production writes used.
- Artifact integrity: `.scratch/python-market-bots/SHA256SUMS` SHA-256 is `aed576a0ce5692dfef1c7595d4b4112732db0a3469803e58a2d7486718526809`; `sha256sum -c` verified all 20 listed files as OK.
- Full offline suite: `python3 -B -m unittest discover -s market_bots/tests -v` ran 25 tests: 23 passed, 2 failed (details below).
- Focused re-run: policy, state/quota, funding, top-up/loss, stop, managed-order, and ambiguous-restart checks ran 12 tests, all passed. Invocation required `PYTHONPATH=<repo-root>` from `market_bots/tests`; a first attempt without it failed import setup only, not product behavior.
- Worker config validation passed (`maker-a: configuration valid`). Fleet generation produced the expected five opt-in services, each with a separate investor state volume; this was generation only, not Compose application or service startup.

## Acceptance coverage

| Criterion | Status | Observable evidence |
|---|---|---|
| Available strategy behavior | Pass | `test_policy` (4 checks): maker inventory skew and passive quotes; trend/bargain/long-term signals; occasional abstention. |
| Initial funding is idempotent over lost response/restart | Pass | `test_initial_deposit_replays_same_key_and_amount_across_restart`: timeout after accepted post, then same key and amount replay; fixture balance credited once. |
| Bounded top-ups and loss-risk accounting | Pass | `test_topups_bounded_and_loss_not_refunded`; `test_deposits_never_hide_a_drawdown_and_gaps_block`; partial buy/sell and IPO reservations checked in equity/position headroom. |
| Stop before/during tick and drain scope | Pass | Stop test prevents any funding; maker stop cancels only confirmed managed orders, preserving manual order. |
| Crash/restart uncertainty | Pass | Lost order receipt followed by absent open order remains quarantined; no duplicate order post. |
| Frozen IPO quota persistence and concurrency | Pass | Quota remains fixed through config/strategy changes; simultaneous different rosters produce one whole plan; identity change is refused. |
| Actual IPO application, including restricted listing rejection and continuing to another eligible IPO | Fail | The two red regression cases below. Application flow is not implemented in the worker. |
| Live integration, container UID/volume/secrets, real API permission enforcement | Not run | Explicitly out of scope; offline fake simulator only. |

## Failures (release-blocking for activation)

### F1 — frozen open IPOs are not applied for (High)

- Preconditions: offline `WorkerTests` simulator; one successful initial funding tick; two Open IPOs and one Upcoming IPO; set fixture to drop the next API response.
- Reproduction: run `python3 -B -m unittest discover -s market_bots/tests -v` from repo root. Focused case: from `market_bots/tests` run `PYTHONPATH=<repo-root> python3 -B -m unittest -v test_worker.WorkerTests.test_every_open_ipo_frozen_even_if_first_application_reply_lost`.
- Expected: first eligible `investor/ipos/apply` POST is attempted, simulated server accepts it and drops its response, yielding `TimeoutError`; frozen plans exist for both open offerings and no duplicate application occurs after restart.
- Actual: `TimeoutError not raised` at `test_worker.py:128`; no application POST was made. Source evidence: `worker.py` tick reads IPOs into `Account`, but no worker method calls `investor/ipos/apply`; quota helper in `store.py` only freezes quotas.

### F2 — restricted offering is not rejected, and eligible second offering is not considered (High)

- Preconditions: offline simulator with ordinary trend worker and two Open IPOs; fixture rejects IPO id 1 with HTTP 403 and would accept id 2.
- Reproduction: run `PYTHONPATH=<repo-root> python3 -B -m unittest -v test_worker.WorkerTests.test_regular_investor_applies_but_cannot_bypass_restricted_ipo` from `market_bots/tests`.
- Expected: attempted application to IPO 1 is denied; worker records/handles that rejection, then applies within its frozen quota to IPO 2.
- Actual: `denied` was `[]` instead of `[1]` at `test_worker.py:153`; IPO 2 also remains unapplied. No IPO application call path exists, so neither the rejection nor fallback behavior is exercised.

## Release risk / capability boundary

Do not activate the fleet. README already says not ready; both failing tests are the missing application capability, not flaky evidence of a complete flow. Strategy, deposit idempotency, quota storage, risk, stop and order restart safety are exercised only against an in-memory fake. Funding is a mock `BankTransfer` against that fake; this does not establish a safe or authorized real rehearsal. The image build, container filesystem/ownership, secret mounts, actual API identity/role behavior, real IPO endpoint schemas, and service isolation remain unverified until separately approved disposable integration QA.
