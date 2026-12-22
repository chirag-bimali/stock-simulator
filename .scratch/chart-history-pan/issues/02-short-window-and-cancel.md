# Correct exact short-window movement and loading cancellation

Status: ready-for-agent
Execution state: Completed
Type: task

## Scope

Fix only the two independent R1 findings in ../review-r1.md (relative to this issue file). Developer owns history.ts and focused continuous unit/browser regression files plus its new correction evidence. Orchestrator owns this ticket and the primary issue log. Preserve all previously passing navigation/cache/source/scaling behavior and unrelated work.

## Acceptance

- Reproduce short date-entry newer-pan overshoot red, then make signed movement exact despite fewer preceding candles than visibleCount.
- Reproduce unpublished loading cancellation on outward zoom red; rendered status clears after abort without extra input/request and anchor remains fixed.
- Execute full frontend unit/build/lint and four browser suites, preserve R1 evidence, and create a new frozen source manifest and concise correction handoff.
- No backend, deployment, commit/push, shared database/trades, unrelated code or skill changes.

## Comments

- Reviewer R1: changes requested. Broad QA R1 passed exercised cases; these additional cases require correction and independent rechecks before acceptance.
- Correction implementation: Completed in card `t_53dc0fb1`, with writes frozen. Parent read the actual three-file correction diff and verified all eight R2 source hashes and both patch digests. Developer reports actual red→green regressions for short-window overshoot and rendered cancellation, 83 unit tests/build/lint/four browser suites passing. Independent Reviewer/QA R2 rechecks are In progress; this ticket's implementation completion is not final feature acceptance or deployment.
