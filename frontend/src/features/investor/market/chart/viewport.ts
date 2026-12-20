type Bucket = { startedAt: string }

export const MIN_CANDLES = 12
export const LIVE_INITIAL_LIMIT = 300
export const LIVE_CANDLE_LIMIT = 1200
export const SYNTHETIC_CANDLE_LIMIT = 1200

const liveHistoryBudgets = [LIVE_INITIAL_LIMIT, 600, LIVE_CANDLE_LIMIT] as const
export function nextLiveHistoryBudget(budget: number) {
  return liveHistoryBudgets.find(value => value > budget) ?? LIVE_CANDLE_LIMIT
}

// Live expansion is driven only by explicit outward user demand and by the
// candles the current anchored window actually needs; sparse buckets, newer
// rows to the right of the anchor, and empty mounts do not expand on their own.
export function shouldExpandLiveHistory(rows: Bucket[], visibleCount: number, anchor: string | null,
  budget: number, demanded: boolean) {
  if (!demanded || budget >= LIVE_CANDLE_LIMIT) return false
  const limit = anchor === null ? Infinity : Date.parse(anchor)
  let available = 0
  for (const row of rows) if (Date.parse(row.startedAt) <= limit) available++
  return available < visibleCount
}

// null follows live. A historical view is anchored to a timestamp, not an array index.
export function windowEnd(rows: Bucket[], count: number, anchor: string | null) {
  const after = anchor === null ? -1 : rows.findIndex(row => row.startedAt > anchor)
  return Math.min(rows.length, Math.max(count, after < 0 ? rows.length : after))
}
export function panAnchor(rows: Bucket[], end: number, count: number, delta: number) {
  const next = Math.max(count, end + delta)
  return next >= rows.length ? null : rows[next - 1].startedAt
}

// A timestamp anchor always marks the right edge, even when zooming out needs
// fewer loaded rows than requested or older pages are still arriving.
export function pinnedWindowEnd(rows: Bucket[], anchor: string | null) {
  if (anchor === null) return rows.length
  const after = rows.findIndex(row => row.startedAt > anchor)
  return after <= 0 ? rows.length : after
}

export function clampCandleCount(count: number, maxCount: number) {
  const upper = Math.max(MIN_CANDLES, maxCount)
  return Math.min(upper, Math.max(MIN_CANDLES, count))
}

// Turn wheel or trackpad movement into a small, continuous zoom factor.
// Trackpad pinch arrives as wheel events with ctrlKey set and tiny pixel deltas.
export function wheelZoomFactor(deltaY: number, deltaMode = 0) {
  if (!deltaY) return 1
  const pixels = deltaY * (deltaMode === 1 ? 16 : deltaMode === 2 ? 200 : 1)
  return Math.exp(Math.max(-0.5, Math.min(0.5, pixels * 0.0015)))
}
