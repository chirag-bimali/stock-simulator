import test from 'node:test'
import assert from 'node:assert/strict'
import { windowEnd, panAnchor } from '../src/features/investor/market/chart/viewport.ts'

test('pan stays on the same buckets as polling rolls history; latest follows new buckets', () => {
  const rows = ['01','02','03','04','05'].map(startedAt => ({ startedAt }))
  const older = panAnchor(rows, 5, 2, -1)
  assert.equal(older, '04'); assert.equal(windowEnd(rows, 2, older), 4)
  const next = [...rows.slice(1), { startedAt: '06' }]
  assert.equal(windowEnd(next, 2, older), 3); assert.equal(windowEnd(next, 2, null), 5)
  assert.equal(panAnchor(next, 3, 2, 100), null)
  assert.equal(windowEnd(next, 4, '01'), 4); assert.equal(windowEnd([], 20, null), 0)
})
