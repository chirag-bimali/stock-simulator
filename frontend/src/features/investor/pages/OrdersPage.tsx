import { useState } from 'react'
import { ScrollText, X } from 'lucide-react'
import { api } from '../../../shared/api/client'
import type { Order, Trade } from '../../../shared/api/types'
import { useApp } from '../../../shared/lib/appContext'
import { useLiveData } from '../../../shared/lib/useLiveData'
import { num, when } from '../../../shared/lib/format'
import { Badge, Card, Empty, ErrorNote, Loading } from '../../../shared/ui/parts'

// Orders page: every order you placed (with a cancel button for open ones) and your trades.

export default function OrdersPage() {
  const { currency, refreshUser, user } = useApp()
  const orders = useLiveData<Order[]>('/investor/orders', 5000)
  const trades = useLiveData<Trade[]>('/investor/trades', 8000)
  const [error, setError] = useState('')

  async function cancel(orderId: number) {
    setError('')
    try {
      await api.post(`/investor/orders/${orderId}/cancel`)
      await refreshUser()
      await orders.reload()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not cancel.')
    }
  }

  if (orders.loading || orders.data === null || trades.loading || trades.data === null) return <Loading />

  return (
    <>
      <ErrorNote message={error} />

      <Card title="My orders" icon={ScrollText}>
        {(orders.data ?? []).length === 0 ? <Empty text="You have not placed any orders yet." /> : (
          <table className="w-full">
            <thead>
              <tr>
                <th className="th">Stock</th><th className="th">Side</th><th className="th">Type</th>
                <th className="th text-right">Quantity</th><th className="th text-right">Filled</th>
                <th className="th text-right">Price</th><th className="th">Status</th><th className="th">Placed</th><th className="th"></th>
              </tr>
            </thead>
            <tbody>
              {(orders.data ?? []).map((order) => (
                <tr key={order.id}>
                  <td className="td font-semibold">{order.symbol}</td>
                  <td className={`td ${order.side === 'Buy' ? 'up' : 'down'}`}>{order.side}</td>
                  <td className="td text-gray-600">{order.type}</td>
                  <td className="td text-right">{order.quantity}</td>
                  <td className="td text-right">{order.filledQuantity}</td>
                  <td className="td text-right">{num(order.limitPrice)}</td>
                  <td className="td"><Badge text={order.status} /></td>
                  <td className="td text-gray-500">{when(order.createdAt)}</td>
                  <td className="td text-right">
                    {(order.status === 'Open' || order.status === 'PartiallyFilled') && (
                      <button className="btn btn-danger" onClick={() => cancel(order.id)}><X size={14} /> Cancel</button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>

      <Card title="My trades" icon={ScrollText}>
        {(trades.data ?? []).length === 0 ? <Empty text="No trades yet." /> : (
          <table className="w-full">
            <thead>
              <tr>
                <th className="th">Stock</th><th className="th text-right">Quantity</th><th className="th text-right">Price</th>
                <th className="th text-right">Value</th><th className="th">Role</th><th className="th">Time</th>
              </tr>
            </thead>
            <tbody>
              {(trades.data ?? []).map((trade) => (
                <tr key={trade.id}>
                  <td className="td font-semibold">{trade.symbol}</td>
                  <td className="td text-right">{trade.quantity}</td>
                  <td className="td text-right">{num(trade.price)}</td>
                  <td className="td text-right">{num(trade.totalValue)}</td>
                  <td className="td text-gray-600">{trade.sellerName === (user?.fullName ?? '') ? 'Sold' : 'Bought'}</td>
                  <td className="td text-gray-500">{when(trade.tradedAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        <p className="mt-2 text-xs text-gray-400">Values are in {currency.code}.</p>
      </Card>
    </>
  )
}
