# Mystic isolated Compose integration exercise — handoff pending

**Status: PREPARED, NOT RUN.** Requires DevOps handoff and explicit confirmation of the exact isolated project/configuration. Do not start Docker services or call any API before that handoff. This file prepares the run against the real worker and exchange; offline fixtures are not integration evidence.

## Build and environment

- Source: `/home/ubuntu/worktrees/stock-playground-python-market-bots`, branch `feature/python-market-bots`, HEAD `f228cf5125921b326fc09c2717d396efc2c8ef0e`.
- Frozen manifest: `.scratch/python-market-bots/SHA256SUMS`, SHA-256 `b2b8a572dd9d57d3c8c4444a70a72db71e3ac5cd2079d1a6e50ff40a9e934aae`.
- Host observed: Linux, Python 3.14.9, Docker 29.10.2, Compose v5.8.1. No daemon/API request was performed for this exercise. Existing tracked/untracked worktree edits were present and left untouched.
- Expected: a dedicated disposable Mystic Compose project, isolated DB volume and API, `api:5080` reachable only over private internal worker network, exact identity match; unique synthetic regular investor accounts and company/officer fixtures supplied by DevOps. Use no existing/demo credentials or data.
- Never use localhost/public proxy for integration. All worker requests go to Compose service name `api:5080`; all observable financial evidence must be read from that actual API/exchange and worker journal.

## Gate before any Docker/API call

Wait for DevOps to provide all of the following in a handoff, then independently verify with the approved project/config only:

1. Exact Compose project name; env file path (do not print contents); base/runtime/overlay file paths; API and worker image tags/digests; explicit permission that this exact disposable project may be queried/started.
2. Dedicated external DB volume name and managed identity (`DatabaseId`, `DatabaseName`) to expect; assurance it contains no valuable data. Expected DB UUID/name must agree with effective API config.
3. Named private and worker networks, proof the worker network is internal, API network membership, no worker published ports/host networking/engine socket, actual CPU/memory/PID caps, and no unrelated containers/volumes in scope.
4. Exact synthetic accounts (numeric ID, lowercase email, ordinary Investor, `isBot=false`) and isolated credential-file paths. No passwords in notes, command arguments, output, or evidence. Provide separate synthetic company/officer credentials and permission to create fixtures if needed.
5. API health/ready and read-only routes, supported API version/schema, starting-account activity expectations, intended fresh IPO symbols/IDs, allotment authority, and stop/recovery contact. Identify whether account/wallet history is fresh; never infer or reset it.
6. Explicit authorization to create disposable account deposits, IPO applications, limit orders and trade matches on this DB, and whether to leave the project running afterward.

Do not create any file-backed secret, invoke Docker, or contact the API until items above arrive. On handoff, run the documented isolated gate: Compose config/ps; inspect exact DB volume and network membership/flags, resource caps, published ports; query managed identity and chosen synthetic account activity before mutation. Verify STOP exists and no worker service is running. Perform one-off, capped, non-root, read-only worker-network negative checks: health/ready works; `db` does not resolve; outbound TCP fails. Never reveal connection strings, credentials, JWTs, or private account data.

## Concrete exercise sequence

All cases use worker image + exact selected Compose project, actual API, and actual exchange. Create unique synthetic fixture names; record IDs (not credentials). Keep global `STOP` set except for a bounded, single-worker tick, restoring it via shell `EXIT` trap. Do not start the fleet as a group. Use an operator-approved isolated scratch location for config/secrets; keep passwords only in mode-restricted files readable by UID/GID 10001, and state/plan volumes scoped to this project.

1. **Preflight + boundaries:** Run `sha256sum -c .scratch/python-market-bots/SHA256SUMS`; run Python unit tests, `worker --check`, and Compose render. Inspect the built image's UID, secret readability without printing data, state ownership, caps, and network isolation. Capture health/ready and managed identity. Confirm exact synthetic investor IDs/roles and zero-or-described deposits, ledger rows, orders, applications. Do not reset accounts.
2. **Synthetic fixture setup:** Through permitted ordinary synthetic company/officer flows, create two normal offerings that can be opened and one upcoming offering. Use supported real endpoints only; read each record back. Prepare a second synthetic ordinary investor for oversubscription. If restricted-IPO 403 coverage is required, designate only a new disposable offering as expansion-only through the approved test DB/operator path, then read the marker back independently. No fixture server, mocked API response, or production-like account.
3. **Wallet/deposit and ledger:** With STOP set, start only one worker. On its first bounded tick, allow the actual initial mock BankTransfer deposit. Read back that exact investor's wallet and ledger; assert one completed deposit, exact configured amount/reference, one credit, and expected balance delta. Verify DB row counts read-only if exposed/approved. Restart the same worker against the same state volume and tick again: assert no extra deposit/ledger entry. Optional top-up: set a bounded nonzero cap, independently establish the threshold, tick, restart, and assert one exact top-up and no cap overrun. Never fabricate an API receipt.
4. **IPO quotas, restart and refund:** Record starting wallet/ledger and all IPO `mySharesRequested`. Allow one eligible tick with two open offerings and one upcoming. For lost-response idempotency, use an approved fault proxy/test hook that drops the reply **after** real API accepts the first POST; prove acceptance from actual investor application, ledger, wallet and DB read. Restart worker using same state/plan volumes; verify no duplicate request/debit. Change spendable cash only via a real permitted deposit/order or another documented exchange operation; independently verify next open-offering request stays within frozen quota and cash-above-reserve. Upcoming gets zero. Verify allocation quotas against config, not an expectation that request equals allotment. Add the second investor to genuinely oversubscribe a fresh eligible IPO; officer allots it through actual exchange; assert exact allotted shares, refund = paid request minus allocated cost, matching ledger/wallet deltas, and repeat allotment does not duplicate refund. If restricted offering is included: assert ordinary investor's real application gets 403, one forbidden attempt is remembered, next eligible IPO proceeds within quota; never elevate identity.
5. **Maker quotes and actual matched trade:** Use a fresh listed synthetic stock/offering with a current eligible price observation and provision actual synthetic share inventory through an approved real allotment (no fabricated holdings). Activate one configured maker at a time. Observe real bids/asks in exchange book with worker journal-confirmed IDs, passive prices and per-order/account/position caps. Activate a second ordinary worker or use an authorized real account to cross a quote through the same matching engine. Read both sides' actual orders/trades, executions, wallet/positions and journal; assert quantities/prices reconcile and no extra shares/cash. Ensure quote cancellations only touch known worker-managed IDs, not manually placed orders.
6. **STOP, drain, restart and recovery:** With at least one confirmed resting maker quote and one manual control order, create STOP. Verify workers cease new deposit/application/order writes and cancel/drain only exact journal-confirmed managed orders; manual order remains. Verify no open managed IDs and actual match/fill accounting. Restart worker while STOP remains; no writes. Remove STOP only for the next expressly approved tick. Separately inject lost reply after an actual accepted order, restart with the same journal; verify no second POST/cancel or adoption even if open orders have disappeared. Do not clear pending state; operator reconciliation only.
7. **Final checks:** Restore STOP, stop workers, read back API ready/DB identity and synthetic wallet/ledger/applications/orders/trades; reconcile every mutation. Ensure no unintended open orders, no unexplained balance changes, no worker containers, and no unexpected network/volume/project changes. Leave isolated API/DB running or tear down only per handoff authorization. Keep evidence scrubbed and limited to synthetic IDs and counts.

## Observable criteria / status before handoff

| Criterion | Status | Evidence required after authorized run |
| --- | --- | --- |
| Build integrity and worker offline tests | Pass (local check) | Frozen manifest check; 20 worker tests and 34 total tests below. |
| Worker config validation | Pass (local check) | `maker-a: configuration valid`; no credentials/API. |
| Compose merged config parse | Not run | Must use approved exact env/base/runtime/overlay after handoff; avoid guessed files or values. |
| Isolated DB identity, worker-network isolation, resource limits | Blocked | DevOps project/network/volume handoff plus approved Docker read-only inspection. |
| Synthetic accounts and roles/preconditions | Blocked | Exact synthetic IDs/roles and read-only API/DB baseline. |
| Real deposit + ledger, restart idempotency | Not run | Actual API accepted deposit, exact wallet/ledger readback before/after real worker restart. |
| IPO quota/request, lost-reply restart, upcoming exclusion | Not run | Real application/debit and wallet/ledger readback, accepted POST with reply dropped, reused durable worker state. |
| Allotment and exact refund, repeat safety | Not run | Real oversubscription + officer allotment and exact application/wallet/ledger readback. |
| Maker quotes and matched exchange trade | Not run | Real order book, worker journal IDs, matching engine executions, both sides' wallet/position reconciliation. |
| STOP drain, manual-order preservation, restart quarantine | Not run | Real exchange before/after reads and durable worker journal; STOP restored. |

## Reproduction / completed local validation

From the source root, no service or credential required:

```sh
sha256sum -c .scratch/python-market-bots/SHA256SUMS
python3 -B -m unittest discover -s market_bots/tests -p test_worker.py -v
python3 -B -m unittest discover -s market_bots/tests -v
python3 -B -m market_bots.worker --check --config market_bots/example.json maker-a
```

Observed on this host: manifest all entries OK; worker suite 20/20 passed; full suite 34/34 passed; `maker-a: configuration valid`. Docker and Compose CLI versions were inspected, but Docker daemon info was not available; no Compose config render, build, container, API, or database operation was attempted. The earlier Windows integration script mentioned by requester is absent from both this source worktree and workspace search. No project files were changed; this exercise is a QA scratch artifact only.

## Risks / blockers

The integration remains unverified until DevOps hands off an authorized disposable project. The app/worker only know `api:5080`; a correct network alias cannot protect against the wrong database behind it, so DB identity is a hard precondition. Do not activate workers before role/account checks, STOP, and DB/network gates pass. Mock/simulated offline tests, source inspection, config validation, or Compose rendering are not real integration evidence. Current source tree does not contain `market-bots-windows-integration.py`; no claim of adapting that script is made.
