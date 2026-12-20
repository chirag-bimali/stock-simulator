# Market visual validation — pass with discrepancies

Compared a fresh build of the working tree with the approved HTML and three PNGs. Chromium used a fresh profile and a loopback-only static server on port 40073, no upstream proxy, synthetic investor fixtures plus populated depth and candle series, and a policy blocking network connections from the page. No exchange mutations or live access.

- **Medium — mobile navigation order.** Chart appears above collapsed depth, but the document’s visible control sequence after the stock picker is Order book sides → Show depth → Expand chart. Align mobile keyboard and reading order to the displayed chart-first layout without changing the desktop grid.
- **Low — narrow header overflow.** At 320×640 with Chromium scrollbars the avatar extends to x=305.73 against a 305px content viewport. The root scrolls to 306px and shows a horizontal scrollbar below the action dock. Reclaim a few pixels in the header; the activity table should retain its own independent horizontal scroll.
- **Low — chart title.** The chart shows TEST instead of Fixture Company. The reference uses the company name here and the symbol in the picker. Prefer the selected company name with symbol fallback.

Desktop 1440×900: book/chart/ticket proportions, depth, typography and activity strip match the reference hierarchy. Mobile 390×844: chart, collapsed depth, activity and sticky actions fit without page overflow. The sell sheet is shorter than the reference but retains controls and visible review CTA. Expanded and collapsed depth; opened Sell, sized to 100% (7 available shares), reviewed 7 TEST at Rs. 10.00 for Rs. 70.00 with zero submissions, and returned to the ticket. No real-device keyboard or screen-reader session was run.

Evidence: desktop.png, mobile.png, mobile-sell.png, narrow.png (all in this directory).
