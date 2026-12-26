import type { Order, Trade } from '../../shared/api/types'

export function isActiveOrder(order: Order) {
  return order.status === 'Open' || order.status === 'PartiallyFilled'
}

export function remainingShares(order: Order) {
  return Math.max(0, order.quantity - order.filledQuantity)
}

export function executionAction(trade: Pick<Trade, 'side'>) {
  return trade.side === 'Buy' ? 'Bought' : 'Sold'
}

export function splitOrders(orders: Order[]) {
  return {
    active: orders.filter(isActiveOrder),
    history: orders.filter(order => !isActiveOrder(order)),
  }
}
