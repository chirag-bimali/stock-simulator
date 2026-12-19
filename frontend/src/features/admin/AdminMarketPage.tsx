import { ArrowLeftRight, ScrollText } from 'lucide-react'
import type { Order, Trade } from '../../shared/api/types'
import { useLiveData } from '../../shared/lib/useLiveData'
import { num, when } from '../../shared/lib/format'
import { Badge, Card, Empty, Loading } from '../../shared/ui/parts'

// Admin: every order and every trade in the market, newest first.

export default function AdminMarketPage() {
  const orders = useLiveData<Order[]>('/admin/orders', 5000)
  const trades = useLiveData<Trade[]>('/admin/trades', 5000)

  if (orders.loading || orders.data === null || trades.loading || trades.data === null) return <Loading />

  return (
    <>
      <Card title="All orders" icon={ScrollText}>
        {(orders.data ?? []).length === 0 ? <Empty text="No orders yet." /> : (
          <table className="w-full">
            <thead>
              <tr>
                <th className="th">#</th><th className="th">Stock</th><th className="th">Side</th><th className="th">Type</th>
                <th className="th text-right">Qty</th><th className="th text-right">Filled</th>
                <th className="th text-right">Limit price</th><th className="th">Status</th><th className="th">Placed</th>
              </tr>
            </thead>
            <tbody>
              {(orders.data ?? []).map((order) => (
                <tr key={order.id}>
                  <td className="td text-gray-400">{order.id}</td>
                  <td className="td font-semibold">{order.symbol}</td>
                  <td className={`td ${order.side === 'Buy' ? 'up' : 'down'}`}>{order.side}</td>
                  <td className="td text-gray-600">{order.type}</td>
                  <td className="td text-right">{order.quantity}</td>
                  <td className="td text-right">{order.filledQuantity}</td>
                  <td className="td text-right">{num(order.limitPrice)}</td>
                  <td className="td"><Badge text={order.status} /></td>
                  <td className="td text-gray-500">{when(order.createdAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>

      <Card title="All trades" icon={ArrowLeftRight}>
        {(trades.data ?? []).length === 0 ? <Empty text="No trades yet." /> : (
          <table className="w-full">
            <thead>
              <tr>
                <th className="th">#</th><th className="th">Stock</th><th className="th">Buyer</th><th className="th">Seller</th>
                <th className="th text-right">Qty</th><th className="th text-right">Price</th><th className="th text-right">Value</th><th className="th">Time</th>
              </tr>
            </thead>
            <tbody>
              {(trades.data ?? []).map((trade) => (
                <tr key={trade.id}>
                  <td className="td text-gray-400">{trade.id}</td>
                  <td className="td font-semibold">{trade.symbol}</td>
                  <td className="td">{trade.buyerName}</td>
                  <td className="td">{trade.sellerName}</td>
                  <td className="td text-right">{trade.quantity}</td>
                  <td className="td text-right">{num(trade.price)}</td>
                  <td className="td text-right">{num(trade.totalValue)}</td>
                  <td className="td text-gray-500">{when(trade.tradedAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
    </>
  )
}
