import test from 'node:test'
import assert from 'node:assert/strict'
import { mergeHistoryPages, olderHistoryCursor, warmup } from '../src/features/investor/market/chart/history.ts'

const minute = 60_000
const start = Date.parse('2024-03-01T00:00:00Z')
const row = (i, close = i) => ({ startedAt: new Date(start + i * minute).toISOString(), open: close, high: close, low: close, close, volume: 1 })
const page = (from, count, nextBefore, extra = {}) => ({
  source: 'Synthetic demo history', candles: Array.from({ length: count }, (_, i) => row(from + i)),
  startUtc: new Date(start).toISOString(), endUtc: new Date(start + 10_000 * minute).toISOString(),
  nextBefore, listedAt: new Date(start - minute).toISOString(), version: 'v1', ...extra,
})

test('older and newer pages merge in time order, dedupe overlaps and keep the oldest cursor', () => {
  const base = page(301, 300, 'cursor-b')
  const older = page(1, 300, 'cursor-a')
  const newer = page(601, 20, null)
  const merged = mergeHistoryPages([base, older, newer])
  assert.ok(merged)
  assert.equal(merged.candles.length, 620)
  assert.equal(merged.candles[0].close, 1)
  assert.equal(merged.candles.at(-1).close, 620)
  assert.equal(merged.nextBefore, 'cursor-a')
  assert.equal(merged.startUtc, base.startUtc)
  assert.equal(merged.endUtc, base.endUtc)
  assert.equal(merged.listedAt, base.listedAt)
  const overlap = mergeHistoryPages([base, page(301, 5, null)])
  assert.equal(overlap.candles.length, 300)
  assert.equal(mergeHistoryPages([]), null)
  assert.equal(mergeHistoryPages([null, undefined]), null)
})

test('anchored zoom demand counts only candles up to the anchored right edge', () => {
  const base = page(301, 300, 'cursor-b')
  // Cropping at row(450) leaves 150 rows at/before the anchored right edge.
  assert.equal(olderHistoryCursor([base], 72, 1200, 5, row(450).startedAt), null)
  assert.equal(olderHistoryCursor([base], 180, 1200, 5, row(450).startedAt), 'cursor-b',
    'rows newer than the anchor must not satisfy demand behind it')
  assert.equal(olderHistoryCursor([base], 90, 1200, 5, row(450).startedAt), null,
    'exactly visibleCount plus warmup at/before the anchor is enough')
  assert.equal(olderHistoryCursor([base], 180, 1200, 5, row(540).startedAt), null,
    '240 rows at/before a newer anchor cover 180 visible plus warmup')
  assert.equal(olderHistoryCursor([base], 180, 1200, 5, null), null,
    'live right edge counts the whole series')
})

test('older history is requested only until the warmup plus visible candle budget is covered', () => {
  const base = page(301, 300, 'cursor-b')
  const older = page(1, 300, 'cursor-a')
  assert.equal(olderHistoryCursor([base], 72), null, 'first page already covers the default view plus warmup')
  assert.equal(olderHistoryCursor([base], 241), 'cursor-b')
  assert.equal(olderHistoryCursor([base], 1200), 'cursor-b')
  assert.equal(olderHistoryCursor([base, older], 540), null)
  assert.equal(olderHistoryCursor([base, older], 541), 'cursor-a')
  assert.equal(olderHistoryCursor([page(1, 300, null)], 500), null)
  assert.equal(olderHistoryCursor(Array.from({ length: 5 }, (_, i) => page(2000 - (i + 1) * 300, 300, `c${i}`)), 1200), null)
  assert.equal(warmup(mergeHistoryPages([base])), 60)
  assert.equal(warmup(mergeHistoryPages([page(1, 300, null)])), 0)
})
