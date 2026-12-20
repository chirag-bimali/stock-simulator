import test from 'node:test'
import assert from 'node:assert/strict'
import { MIN_CANDLES, LIVE_INITIAL_LIMIT, LIVE_CANDLE_LIMIT, SYNTHETIC_CANDLE_LIMIT, clampCandleCount, nextLiveHistoryBudget, shouldExpandLiveHistory, wheelZoomFactor } from '../src/features/investor/market/chart/viewport.ts'

test('wheel zoom is gradual for trackpad deltas and keeps the old button shortcut compatible', () => {
  const fine = wheelZoomFactor(40)
  assert.ok(fine > 1 && fine < 1.1, `wheel step should be finer than the old 12-candle jump: ${fine}`)
  assert.ok(wheelZoomFactor(-40) < 1)
  assert.ok(wheelZoomFactor(3) > 1 && wheelZoomFactor(3) < fine)
  assert.equal(wheelZoomFactor(0), 1)
  assert.ok(wheelZoomFactor(100, 1) > wheelZoomFactor(100, 0), 'line-mode wheel deltas scale like pixels')
  assert.ok(wheelZoomFactor(100000, 0) <= Math.exp(0.5), 'single wheel event is bounded')
  assert.equal(clampCandleCount(72 * 5 / 6, LIVE_CANDLE_LIMIT), 60)
})

test('horizontal zoom bounds allow deeper synthetic history but stay bounded', () => {
  assert.equal(MIN_CANDLES, 12)
  assert.equal(LIVE_CANDLE_LIMIT, 1200)
  assert.equal(LIVE_INITIAL_LIMIT, 300)
  assert.ok(SYNTHETIC_CANDLE_LIMIT > 300)
  assert.equal(clampCandleCount(1, LIVE_CANDLE_LIMIT), MIN_CANDLES)
  assert.equal(clampCandleCount(5000, SYNTHETIC_CANDLE_LIMIT), SYNTHETIC_CANDLE_LIMIT)
  assert.equal(clampCandleCount(5000, 2), MIN_CANDLES)
})

test('live history budget expands progressively only for actual window demand, including anchor offset and sparse rows', () => {
  assert.equal(nextLiveHistoryBudget(300), 600)
  assert.equal(nextLiveHistoryBudget(600), 1200)
  assert.equal(nextLiveHistoryBudget(1200), 1200)
  const base = Date.parse('2026-03-01T00:00:00Z')
  const rows = Array.from({ length: 300 }, (_, i) => ({ startedAt: new Date(base + i * 60_000).toISOString() }))
  const anchor = rows[71].startedAt
  assert.equal(shouldExpandLiveHistory(rows, 300, null, 300, true), false)
  assert.equal(shouldExpandLiveHistory(rows, 360, null, 300, true), true, 'outward zoom beyond loaded live rows')
  assert.equal(shouldExpandLiveHistory(rows, 360, null, 600, true), true, 'sparse rows below demand still expand toward the ceiling')
  assert.equal(shouldExpandLiveHistory(rows, 360, null, 1200, true), false, 'no expansion beyond live ceiling')
  assert.equal(shouldExpandLiveHistory(rows, 1200, null, 1200, true), false)
  assert.equal(shouldExpandLiveHistory(rows.slice(0, 150), 200, null, 300, true), true, 'sparse executed buckets do not satisfy zoom demand')
  assert.equal(shouldExpandLiveHistory([], 72, null, 300, true), true, 'empty initial window still needs older executed buckets after demand')
  assert.equal(shouldExpandLiveHistory(rows, 100, anchor, 300, true), true, 'newer rows to the right do not satisfy anchored demand')
  assert.equal(shouldExpandLiveHistory(rows, 72, anchor, 300, true), false)
  assert.equal(shouldExpandLiveHistory(rows, 360, null, 300, false), false, 'no expansion without explicit outward user demand')
  assert.equal(shouldExpandLiveHistory([], 72, null, 300, false), false, 'empty mount does not auto-expand')
  assert.equal(shouldExpandLiveHistory(rows.slice(0, 10), 72, null, 300, false), false, 'sparse mount does not auto-expand')
})
