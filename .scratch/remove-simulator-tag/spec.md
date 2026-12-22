# Remove the Simulator tag from investor header branding

## Scope

Remove only the visible `Simulator` badge from the top application branding in the shared investor header. Preserve the logo, `Stock Playground` name, navigation, mobile switcher, virtual-balance control, avatar and all other simulator/virtual disclosures.

## Target revision

Implement against the current dirty working tree on branch `development`; preserve all unrelated modified and untracked files. No branch change, reset, commit, push, deployment, restart or dependency change.

## Implementation files

- `frontend/src/features/investor/InvestorShell.tsx` — remove the `inv-badge` span only.

Leave the now-unused `.inv-badge` styles in place to keep the diff minimal, matching existing unused terminal styles.

## Acceptance

1. The investor header no longer renders the `Simulator` badge, while the brand link, logo, name and nav remain intact.
2. Other disclosures (`Virtual balance`, `Virtual` ticket tag, `Virtual exchange` footer, wallet simulator note, login demo accounts) are unchanged.
3. `frontend` builds successfully; focused investor navigation tests and lint remain green.
