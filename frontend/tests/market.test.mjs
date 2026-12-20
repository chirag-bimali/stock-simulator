import test from 'node:test'
import assert from 'node:assert/strict'
import * as market from '../src/features/investor/market/orders.ts'

test('sellable shares exclude only remaining sells for this instrument', () => {
  const open = [
    {stockId: 7, side: 'Sell', quantity: 12, filledQuantity: 5},
    {stockId: 7, side: 'Buy', quantity: 10, filledQuantity: 0},
    {stockId: 8, side: 'Sell', quantity: 10, filledQuantity: 0},
  ]
  assert.equal(market.sellable(7, [{stockId:7, quantity:20}], open), 13)
  assert.equal(market.sellable(7, [], open), 0)
})

test('order limits use net wallet, whole shares and cents', () => {
  assert.equal(market.capacity('Buy', 1.15, 0, .05), 23)
  assert.equal(market.capacity('Sell', 0, 7, .05), 7)
  for (const [qty, price] of [[1.5, 1], [1, 0], [1, .001], [21, 1], [0, 1]])
    assert.ok(market.invalidOrder(qty, price, 20, 'Limit'))
  assert.equal(market.invalidOrder(20, 1, 20, 'Limit'), '')
})

for (const [cash, quote, expected] of [[20.25, 10.125, 2], [20.24, 10.124, 1], [20.25, 10.1251, 1]]) {
  test(`cash ${cash} buys ${expected} shares at ${quote}`, () => {
    assert.equal(market.capacity('Buy', cash, 0, quote), expected)
  })
}

test('cent precision applies to limit inputs, not the last market quote', () => {
  assert.equal(market.invalidOrder(1, 10.125, 7, 'Market'), '')
  assert.match(market.invalidOrder(1, 10.125, 7, 'Limit'), /two decimals/)
  assert.ok(market.invalidOrder(1, NaN, 7, 'Market'))
})

test('a partially executed market order reports unfilled shares as not resting', () => {
  assert.match(market.outcome({id:12, symbol:'ABC', side:'Buy', type:'Market', status:'Filled', quantity:10, filledQuantity:3}), /3 of 10 filled.*7 unfilled.*not resting/i)
})

test('depth totals accumulate away from the best level, spread needs both sides', () => {
  const levels = [{price:11,quantity:4},{price:12,quantity:9}]
  assert.deepEqual(market.depth(levels).map(x => x.total), [4,13])
  assert.equal(market.spread({buys:[{price:10}], sells:levels}),1)
  assert.equal(market.spread({buys:[], sells:levels}),null)
})

test('NPT date includes the day change', () => {
  assert.match(market.npt('2026-02-01T20:00:00Z'), /02 Feb.*01:45/)
})
