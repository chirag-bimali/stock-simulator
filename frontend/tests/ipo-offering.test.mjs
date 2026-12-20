import test from 'node:test'
import assert from 'node:assert/strict'
import { IPO_PAGE_SIZE, ipoIndexReducer, ipoPage } from '../src/features/investor/ipoOffering.ts'

const ipos = (count) => Array.from({ length: count }, (_, index) => ({ id: index + 1 }))

test('the offering index shows ten IPOs per page with bounded navigation', () => {
  assert.equal(IPO_PAGE_SIZE, 10)

  const first = ipoPage(ipos(23), 0)
  assert.deepEqual(first.items.map((ipo) => ipo.id), [1, 2, 3, 4, 5, 6, 7, 8, 9, 10])
  assert.equal(first.page, 0)
  assert.equal(first.pageCount, 3)
  assert.equal(first.hasPrevious, false)
  assert.equal(first.hasNext, true)

  const middle = ipoPage(ipos(23), 1)
  assert.deepEqual(middle.items.map((ipo) => ipo.id), [11, 12, 13, 14, 15, 16, 17, 18, 19, 20])
  assert.equal(middle.hasPrevious, true)
  assert.equal(middle.hasNext, true)

  const last = ipoPage(ipos(23), 2)
  assert.deepEqual(last.items.map((ipo) => ipo.id), [21, 22, 23])
  assert.equal(last.hasPrevious, true)
  assert.equal(last.hasNext, false)
})

test('page boundaries clamp at exact multiples and when polling shrinks the list', () => {
  const exact = ipoPage(ipos(20), 1)
  assert.deepEqual(exact.items.map((ipo) => ipo.id), [11, 12, 13, 14, 15, 16, 17, 18, 19, 20])
  assert.equal(exact.pageCount, 2)
  assert.equal(exact.hasPrevious, true)
  assert.equal(exact.hasNext, false)

  const pastEnd = ipoPage(ipos(20), 4)
  assert.equal(pastEnd.page, 1)
  assert.deepEqual(pastEnd.items.map((ipo) => ipo.id), [11, 12, 13, 14, 15, 16, 17, 18, 19, 20])
  assert.equal(pastEnd.hasNext, false)

  const beforeStart = ipoPage(ipos(20), -3)
  assert.equal(beforeStart.page, 0)
  assert.deepEqual(beforeStart.items.map((ipo) => ipo.id), [1, 2, 3, 4, 5, 6, 7, 8, 9, 10])
  assert.equal(beforeStart.hasPrevious, false)

  const shrunk = ipoPage(ipos(7), 2)
  assert.equal(shrunk.page, 0)
  assert.equal(shrunk.pageCount, 1)
  assert.deepEqual(shrunk.items.map((ipo) => ipo.id), [1, 2, 3, 4, 5, 6, 7])
  assert.equal(shrunk.hasPrevious, false)
  assert.equal(shrunk.hasNext, false)

  const single = ipoPage(ipos(10), 0)
  assert.equal(single.pageCount, 1)
  assert.equal(single.hasNext, false)

  const empty = ipoPage([], 3)
  assert.equal(empty.page, 0)
  assert.equal(empty.pageCount, 0)
  assert.deepEqual(empty.items, [])
  assert.equal(empty.hasPrevious, false)
  assert.equal(empty.hasNext, false)
})

test('changing IPO tab resets to the first page', () => {
  const next = ipoIndexReducer({ tab: 'current', page: 2 }, { type: 'tab', tab: 'results' })
  assert.deepEqual(next, { tab: 'results', page: 0 })
})

test('paging actions stay in bounds and poll updates clamp a now-empty page', () => {
  let state = ipoIndexReducer({ tab: 'current', page: 0 }, { type: 'page', page: 1, total: 23 })
  assert.equal(state.page, 1)

  state = ipoIndexReducer(state, { type: 'page', page: 99, total: 23 })
  assert.equal(state.page, 2)

  state = ipoIndexReducer(state, { type: 'page', page: -4, total: 23 })
  assert.equal(state.page, 0)

  state = ipoIndexReducer({ tab: 'current', page: 2 }, { type: 'clamp', total: 8 })
  assert.equal(state.page, 0)
  assert.equal(state.tab, 'current')

  state = ipoIndexReducer({ tab: 'results', page: 2 }, { type: 'clamp', total: 15 })
  assert.equal(state.page, 1)
  assert.equal(state.tab, 'results')
})

test('range and page labels describe partial, full and empty pages', () => {
  const first = ipoPage(ipos(23), 0)
  assert.equal(first.rangeLabel, '1–10 of 23 IPOs')
  assert.equal(first.pageLabel, 'Page 1 of 3')

  const middle = ipoPage(ipos(23), 1)
  assert.equal(middle.rangeLabel, '11–20 of 23 IPOs')
  assert.equal(middle.pageLabel, 'Page 2 of 3')

  const last = ipoPage(ipos(23), 2)
  assert.equal(last.rangeLabel, '21–23 of 23 IPOs')
  assert.equal(last.pageLabel, 'Page 3 of 3')

  const full = ipoPage(ipos(10), 0)
  assert.equal(full.rangeLabel, '1–10 of 10 IPOs')
  assert.equal(full.pageLabel, 'Page 1 of 1')

  const empty = ipoPage([], 0)
  assert.equal(empty.rangeLabel, '0 IPOs')
  assert.equal(empty.pageLabel, 'Page 1 of 1')
})
