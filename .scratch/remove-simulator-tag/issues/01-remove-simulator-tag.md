# Remove the visible Simulator tag from the top header branding

Status: ready-for-agent
Execution state: Completed
Type: task

## Objective

Implement the minimal removal described in `../spec.md`: delete the `Simulator` badge span from `frontend/src/features/investor/InvestorShell.tsx`, leaving logo, name, navigation and every other simulator disclosure unchanged. No deployment is authorized.

## Verification

Confirm the badge is absent from rendered shell markup, run the focused investor navigation test, lint and the frontend production build, and confirm unrelated dirty work is untouched.

## Comments

- Implementation started against current working-tree revision `f744ba5d59f74069a0655ace2a6b3c646ecfc1e8` on branch `development`.
- Completed: removed only the `inv-badge` `Simulator` span from `frontend/src/features/investor/InvestorShell.tsx`. `node --test tests/investor-nav.test.mjs` passed 12/12, `npm run lint` passed with pre-existing warnings only, and `npm run build` succeeded. Built JS contains zero `Simulator`/`inv-badge` references; brand, nav, virtual balance, avatar and other disclosures remain. No deployment or commit performed.
