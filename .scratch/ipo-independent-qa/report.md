# Independent investor IPO QA

## Build and isolation
- Tested local Vite application at `http://127.0.0.1:5173/investor/ipo`, Chrome via isolated `ipo-independent` browser session.
- Repository HEAD `fdac7ef8d3cd42b53e52fcb3eaefc0743c50f77b` has pre-existing working changes. Tested `IpoPage.tsx` SHA-256 `2ff53422f738113c86ca43837211b6f722b81b9ba0da1e09a88dce56605e70d3` (matches assigned prefix).
- Injected synthetic localStorage user and replaced all browser fetches before startup. Every API response was a browser fixture; no real authentication, database writes or transactions. Request log contains no non-GET operations.
- Fixtures: 23 Open, 12 Upcoming, 11 Allotted, 2 Closed records. Synthetic contact data only. `fixture-init.js` is the reproducible before-startup injection; use CDP `Page.addScriptToEvaluateOnNewDocument` then navigate to local Vite URL. It never falls back to upstream fetch.
- Evidence: `evidence/browser-evidence.json` records actual page identities, ranges, disabled controls, focus and request log. Screenshots are in `evidence/`.

## Acceptance observations
| Criterion / observable test | Status | Verified result |
|---|---|---|
| More than ten records, first/middle/last pages | Pass | Open IDs 1–10, 11–20, 21–23; ranges 1–10/11–20/21–23 of 23; first Previous disabled, last Next disabled. |
| Exact ten-record boundary | Pass | Browser: 20 records ends on page 2 with IDs 11–20, Next disabled. Existing unit suite also tests ten records. |
| Independent category counts and paging | Pass | Counts 23/12/13; Upcoming page 2 has UP11–12; results page 2 has AL11, CL01–02. |
| Tabs reset page | Pass | Current page 3 → Upcoming page 1; Upcoming page 2 → Current page 1. |
| Poll shrink and regrowth | Pass | Real 8-second polling: Open page 3, 23→7 yields page 1/1 and both controls disabled; regrowth to 23 remains page 1, not stale page 3. |
| Poll shrink to zero | Pass | `0 IPOs`, category-specific empty message, no pager; regrowth resumes first page. |
| Upcoming informational state | Pass | No Apply/View actions; expanded details show opening date 15 Jan 2027, verified note and application-opening explanation. |
| Closed refund messaging | Pass | Expanded Closed row states closed without allotment and applicants were refunded; no Apply/View actions. This validates copy only, NOT actual refund settlement. |
| Allotted / Not allotted details | Pass | Allotted shows 25 shares and requested 100; unsuccessful shows zero and Not allotted, consistent with summary and details. |
| In-place details | Pass | Disclosure expands facts including sector, money, formatted shares, contact and dates; collapse works with keyboard Space while summary focused. |
| Apply/View routing | Pass | Apply opens `/investor/ipo/1/apply` with shares form; View opens `/investor/ipo/2/apply` with existing 100-share Applied state and no application form. No submission attempted. |
| Relevant invalid input | Pass | Apply-page shares=0 fails native validity: “Value must be greater than or equal to 1.” No transaction executed. |
| Desktop and narrow presentation | Pass | Visually inspected 1440×1000 and 320×740; also checked 390×844. No horizontal document overflow; category controls wrap on narrow view. Screenshots show readable rows/actions and desktop details. |
| Keyboard access | Pass (limited) | Native summary is focusable and Space toggles disclosure. Page turn moves focus to `#ipo-heading`. Full keyboard-only navigation and assistive-technology announcement not audited. |
| Visible initial-load error and manual retry | Fail | 503 on mount results in indefinite “Loading...” instead of visible error/retry (F1). |
| Visible polling failure/stale status | Fail | 503 after successful load silently retains old rows with no stale/error indication (F2). |
| Automatic recovery | Pass | After restoring fixture responses, next real poll restores the index without reload. |
| Live refund correctness, backend authorization, actual application submission | Not run | Intentionally excluded to avoid DB changes and transactions; fixture checks do not prove these. |

## Failures
### F1 — Initial IPO failure is displayed as endless loading
- Severity: Medium. Functional / error recovery.
- Preconditions: injected fixture, local IPO route; set `qa.mode='error'` before mounting the index.
- Steps: (1) With fixture active, set `qa.mode='error'`. (2) Navigate client-side to `/investor/ipo/999/apply`, then `/investor/ipo` to remount without resetting fixtures. (3) Wait for request completion and at least one 8-second polling interval.
- Expected: visible service-failure message and retry option, not an active loading indicator after a completed failure.
- Actual: content is only `Loading...`; fixture returns 503 JSON `{message:'QA service unavailable'}`. Returning mode to `ok` allows automatic recovery on next poll.
- Evidence: `evidence/initial-error-loading.png`; browser execution output; source `IpoPage.tsx:65` returns Loading when data is null and never renders `ipos.error`.

### F2 — Failed refresh gives no stale-data warning
- Severity: Medium. UX / data freshness.
- Preconditions: IPO index successfully loaded with synthetic rows.
- Steps: (1) Set `qa.mode='error'`. (2) Wait at least 9 seconds for the 8-second IPO poll. (3) Inspect the list and visible page text.
- Expected: keep last successful data but clearly indicate failed refresh/stale state and permit retry.
- Actual: ten old rows remain, no visible service error or stale indication. Restoring `qa.mode='ok'` recovers automatically.
- Evidence: actual browser observation `pollErrorVisible:false, stillRows:10`; `IpoPage.tsx` does not use `ipos.error`. This and F1 share an underlying omitted error rendering but represent different user-visible states.

## Development checks and release risk
- Executed `node --test tests/ipo-offering.test.mjs`: 5 tests passed, zero failed. No source edits.
- No captured uncaught errors or unhandled promise rejections in the fixture session.
- New full build, production deployment, real API schema interoperability, browser matrix, screen reader audit, backend permissions and financial correctness were not tested. No product fixes made.
- Release risk: silent outages and stale status/actions can confuse investors. Actual apply/refund financial behavior remains outside this evidence.

## Artifacts
Only `.scratch/ipo-independent-qa/` was created for this task: report, fixture initializer, browser evidence and screenshots. Product files untouched.
