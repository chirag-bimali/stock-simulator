# Keep compact chart readable during loading and errors

Status: ready-for-agent
Execution state: Completed
Type: task

## Confirmed finding and approved design direction

Designer rejected the 320px unexpanded history-error state; independent QA R2 reproduced actual SVG height 0px, and loading height 11.05px. DOM candles and fitting buttons do not make a readable chart. The existing fixed-height host and flex children allow feedback to consume the plot. See ../qa-r2/report.md, geometry-compact.json and 320-focused-retry.png.

The approved minimal correction is to let a narrow chart card grow vertically with a readable plot minimum. Preserve the existing light design, disclosure, full loading/error message, Retry, optional Older/Newer and all controls. Do not hide feedback, overlay it on candles, require fullscreen, or change history behavior. Expanded mode must remain viewport-contained and usable. Check actual chart-container width as well as phone viewport width.

## Allowed implementation

Developer is the sole writer for chart/chart.css and market/terminal.css as needed, plus focused frontend browser regression coverage. No history controller or financial/backend edits. Orchestrator owns this ticket/spec. All previous R2 behavior must remain unchanged; unrelated backend/HGEN work remains untouched.

## Acceptance

- Reproduce the actual full-terminal 320px unexpanded loading/error collapse with a red rendered regression, then make the same test pass on normal/loading/error/Retry recovery while the card can grow in document flow.
- Designer's explicit minimum: the actual rendered SVG must be at least 144 CSS px tall in the embedded/unexpanded chart, including loading and Retry, matching Plot.tsx's existing minimum drawing height. A wrapper or viewBox value alone is not proof. Candles, price/time axes, volume and enabled studies must remain visually distinguishable with disclosure, feedback, focus outlines and all controls visible together. Measure and capture 320/390/861; wide idle layout should stay unchanged.
- Verify 320/390, 861 narrow desktop chart column, 1024/1440, expanded/close/focus and a short-height viewport. No footer clipping, page-width overflow, activity overlap, trapped page scrolling or sticky Buy/Sell obstruction.
- Preserve source isolation, exact pan/cancellation fixes, bounded cache and all prior behavior. Execute unit/build/lint and four existing browser suites plus the focused new regression. Record source/config hashes and full changed-file set including CSS for same-revision independent checks.
- No deployment, commit/push, branch change, shared DB/trades/service restart, unrelated source/profile/skill changes. Preserve all earlier evidence; use a new layout-correction report/evidence directory, then freeze writes.

## Comments

- Reviewer R2 accepted navigation fixes; QA R2 passed behavior and all official gates but rejected this visual state. No verifier is currently exercising the source, so a single corrective Developer may now write the allowed CSS/tests.
- Implementation queued and read back as card `t_2e127376`, Developer profile with per-task `openai-codex` / `gpt-6.1-sol`; no completion claimed yet. Independent verification of the full final source set will follow its frozen handoff.
- Designer clarification: embedded host/card growth must be based on available chart space, not phone viewport width alone. Do not apply unbounded growth to the expanded dialog; at short supported heights keep Close and the entire footer reachable, using contained vertical scrolling if needed. No new visual redesign is requested.
- Implementation handoff Completed in `t_2e127376`: only two CSS files and a new focused browser test changed; all eight accepted R2 files remain byte-identical. Parent read the actual diff/report and verified the final 11-file manifest `5a7220118da0ff25935e93b8160416b157de38f8e45fb53be778209d43096602` and both patch digests. Developer reports 280px compact plots, retained disclosures/controls, in-flow host growth and bounded expanded scrolling, with actual red→green screenshots/geometry. Reviewer, QA and Designer are independently checking that same frozen final version; no final acceptance or deployment claimed. Developer preserved an initial interaction wheel-handler timing failure and its successful unchanged rerun for QA assessment.
- Final Reviewer and Designer gates: Completed, both accepted the same final manifest. Reviewer verified all 11 entries, prior 8 R2 entries, 6 configs and both patches; 24 focused tests pass and no new blocker/security issue was found. Designer inspected final actual 320/390/861/wide and expanded captures, accepts the 280px readable compact plot and closes the original visual blocker. Short dialogs legitimately use internal scrolling to reach footer/Restore. QA's independent final execution remains Pending; no source writes or deployment authorized.
- Final QA: Completed, accepted on the unchanged final manifest. 83 unit tests, build/lint and five browser suites passed on first independent attempts. Compact loading/error/Retry geometry, actual 599/600/601 container boundaries, normal document/dock flow, short expanded dialog scrolling and all independent Escape/focus cases passed. Parent verified final source/config/artifact hashes; no remaining local acceptance blocker. Deployment remains separate and unperformed.
