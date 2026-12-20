# Local Markdown issue tracker

Use one directory per feature: `.scratch/<feature-slug>/`. Paths below are relative to that directory.

- **Publish:** Create the directory if needed. Write the spec to `spec.md` and each ticket to `issues/<NN>-<slug>.md`. Number tickets from `01` within each feature; never combine tickets in one file.
- **Fetch:** Read the referenced path, or find the numbered ticket in the feature’s `issues/` directory.
- **Triage:** Put `Status: <label>` near the top using a [triage label](triage-labels.md). Append conversation history under `## Comments` at the bottom.

## Wayfinding

For `/wayfinder`, use `.scratch/<effort>/map.md` with `## Notes`, `## Decisions so far`, and `## Fog`. Keep each question in a numbered child ticket under that effort’s `issues/`.

- Record the question in the body and its `Type:` as `research`, `prototype`, `grilling`, or `task`.
- List blockers near the top as `Blocked by: NN, NN`. A ticket is unblocked when every listed ticket is `resolved`.
- To claim work, choose the lowest-numbered open, unblocked, unclaimed ticket. Save `Status: claimed` before starting.
- To resolve it, append the answer under `## Answer`, set `Status: resolved`, then add the gist and a link to the ticket under `## Decisions so far` in `map.md`.
