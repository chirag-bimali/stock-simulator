import type { Holding, Order, OrderBook, OrderBookLevel } from '../../../shared/api/types'

export function sellable(stockId: number, holdings: Holding[], open: Order[]) {
  const owned = holdings.find(h => h.stockId === stockId)?.quantity ?? 0
  const reserved = open.filter(o => o.stockId === stockId && o.side === 'Sell')
    .reduce((sum, o) => sum + o.quantity - o.filledQuantity, 0)
  return Math.max(0, owned - reserved)
}

export function capacity(side: Order['side'], cash: number, shares: number, price: number) {
  if (side === 'Sell') return shares
  const quoteUnits = Math.round(price * 10_000)
  return quoteUnits > 0 ? Math.max(0, Math.floor(Math.round(cash * 10_000) / quoteUnits)) : 0
}

export function invalidOrder(qty: number, price: number, max: number, type: Order['type']) {
  if (!Number.isSafeInteger(qty) || qty < 1) return 'Enter a positive whole number of shares.'
  if (!Number.isFinite(price) || price <= 0) return type === 'Market' ? 'Waiting for a valid market quote.' : 'Enter a positive limit price.'
  if (type === 'Limit' && Math.round(price * 100) / 100 !== price) return 'Enter a limit price with at most two decimals.'
  if (qty > max) return `Available for this order: ${max} shares.`
  return ''
}

export function outcome(o: Order) {
  const left = o.quantity - o.filledQuantity
  const state = o.status === 'PartiallyFilled' ? 'Partially filled' : o.status
  return `#${o.id} ${o.symbol} · ${state}. ${o.filledQuantity} of ${o.quantity} filled.${left > 0 ? ` ${left} unfilled (${o.type === 'Market' || o.status === 'Cancelled' ? 'not resting' : 'resting'}).` : ''}`
}

export function depth(levels: OrderBookLevel[]) {
  let total = 0
  return levels.map(level => ({...level, total: total += level.quantity}))
}
export function spread(book: OrderBook) {
  return book.sells.length && book.buys.length ? book.sells[0].price - book.buys[0].price : null
}
const time = new Intl.DateTimeFormat('en-GB', {timeZone:'Asia/Kathmandu', day:'2-digit', month:'short', hour:'2-digit', minute:'2-digit'})
export function npt(iso: string) { return time.format(new Date(iso)) }
