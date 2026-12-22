import test from 'node:test'
import assert from 'node:assert/strict'
import { mergeHistoryPages, warmup } from '../src/features/investor/market/chart/history.ts'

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

// Navigation coverage (including anchored zoom demand) is exercised through
// SyntheticHistory in chart-continuous.test.mjs, rather than a page-count cap.
test('warmup reserves preceding closes except at the true publication floor', () => {
  assert.equal(warmup(mergeHistoryPages([page(301, 300, 'cursor-b') ])), 60)
  assert.equal(warmup(mergeHistoryPages([page(1, 300, null)])), 0)
  assert.equal(warmup(page(301, 20, 'cursor-b')), 19)
  assert.equal(warmup(null), 0)
})
