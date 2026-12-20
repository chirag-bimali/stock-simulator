# Two-axis chart scaling

User authorization: implement TradingView-style horizontal candle compression and vertical price scaling. The user subsequently explicitly authorized production deployment after completion of the checks. This remains limited to the requested interactions, not a full TradingView clone or unrelated releases.

## Approved direction

Retain the existing SVG chart and appearance. Add finer proportional horizontal zoom, deeper bounded history when candles exist, manual vertical scaling by dragging the right price axis, and an accessible auto-fit reset. Preserve chart navigation, indicators, live/synthetic separation, and financial business logic. Touch gestures must not interfere with ordinary browser interaction outside the chart.

## Acceptance criteria

- Wheel, keyboard and buttons provide proportional horizontal zoom with narrower candle spacing and bounded resource usage.
- Deeper zoom retrieves more history rather than simply removing the visible-count clamp. Live mode must remain executed trades; synthetic history stays explicitly opt-in and labeled. Progressively request 300, 600, then at most 1,200 UTC buckets in live mode when outward zoom demands it, preserving small delta polling and the viewport anchor. The legacy endpoint remains capped at 300 unless the caller explicitly opts into bounded deep history. Sparse buckets stay empty; 1,200 requested buckets do not guarantee that many executed candles.
- Right price-axis drag compresses and stretches candle height independently of time panning. A keyboard-accessible control resets auto-fit.
- Indicators retain correct warmup and source/time ordering. Delayed or failed history loads cannot replace the wrong stock or timeframe or silently break navigation.
- Focus, viewport anchoring, fullscreen behavior, chart modes and responsive layouts remain usable.
- Frontend tests, build, lint and isolated browser interaction checks run against the same snapshot independently reviewed. Run backend checks if backend changes become necessary.
- Production release is conditionally authorized after all implementation, review and QA gates pass; use the verified candidate and a rollback backup, preserving shared data and unrelated work. No shared database modifications, trading operations, commits or pushes are authorized.

## Verification

Recovered implementation snapshot: `/home/ubuntu/.hermes/profiles/orchestrator/cache/scratch/chart-scaling-verification/revision-1.sha256`.

Developer session failed at provider handoff after making source and test changes. The implementation is not yet accepted. Reviewer and QA will verify the same frozen working tree before any follow-up edits.
