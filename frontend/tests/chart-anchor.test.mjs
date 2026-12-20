import test from 'node:test'
import assert from 'node:assert/strict'
import { pinnedWindowEnd } from '../src/features/investor/market/chart/viewport.ts'

test('a historical anchor keeps the right edge pinned while zoom grows or older pages prepend', () => {
  const rows = ['01', '02', '03', '04', '05'].map(startedAt => ({ startedAt }))
  assert.equal(pinnedWindowEnd(rows, '03'), 3)
  const older = [{ startedAt: '00' }, ...rows]
  assert.equal(pinnedWindowEnd(older, '03'), 4)
  assert.equal(pinnedWindowEnd(rows, null), 5)
  assert.equal(pinnedWindowEnd(rows.slice(1), '01'), 4)
})
