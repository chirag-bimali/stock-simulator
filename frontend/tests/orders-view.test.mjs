import test from 'node:test'
import assert from 'node:assert/strict'
import { splitOrders, remainingShares, executionAction } from '../src/features/investor/ordersView.ts'

const order = (id, status, quantity, filledQuantity) => ({
  id, status, quantity, filledQuantity,
})

test('active orders are separated from filled and cancelled history in API order', () => {
  const orders = [
    order(5, 'Cancelled', 8, 3),
    order(4, 'Open', 6, 0),
    order(3, 'Filled', 2, 2),
    order(2, 'PartiallyFilled', 7, 2),
  ]

  const result = splitOrders(orders)

  assert.deepEqual(result.active.map(item => item.id), [4, 2])
  assert.deepEqual(result.history.map(item => item.id), [5, 3])
  assert.equal(remainingShares(result.active[0]), 6)
  assert.equal(remainingShares(result.active[1]), 5)
})

test('partially filled then cancelled orders remain in history with their fills intact', () => {
  const cancelled = order(42, 'Cancelled', 12, 5)
  const result = splitOrders([cancelled])

  assert.deepEqual(result.active, [])
  assert.equal(result.history[0], cancelled)
  assert.equal(result.history[0].filledQuantity, 5)
  assert.equal(remainingShares(cancelled), 7)
})

test('execution side uses API side when buyer and seller share the same name', () => {
  const tradeFromApi = {
    id: 33,
    stockId: 7,
    symbol: 'SAME',
    quantity: 4,
    price: 2,
    totalValue: 8,
    buyerName: 'Alex Kim',
    sellerName: 'Alex Kim',
    tradedAt: '2026-12-26T00:00:00Z',
    side: 'Buy',
    type: 'Market',
  }

  assert.equal(executionAction(tradeFromApi), 'Bought')
  assert.equal(executionAction({ ...tradeFromApi, side: 'Sell' }), 'Sold')
})
