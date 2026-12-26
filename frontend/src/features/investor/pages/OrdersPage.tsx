import { useState } from 'react'
import { CircleDollarSign, Clock3, ScrollText, X } from 'lucide-react'
import { api } from '../../../shared/api/client'
import type { Order, Trade } from '../../../shared/api/types'
import { useApp } from '../../../shared/lib/appContext'
import { useLiveData } from '../../../shared/lib/useLiveData'
import { num, when } from '../../../shared/lib/format'
import { AccessibleDialog } from '../../../shared/ui/AccessibleDialog'
import { Badge, Card, Empty, ErrorNote, Loading } from '../../../shared/ui/parts'
import { remainingShares, splitOrders } from '../ordersView'

export default function OrdersPage() {
  const { currency, refreshUser, user } = useApp()
  const orders = useLiveData<Order[]>('/investor/orders', 5000)
  const trades = useLiveData<Trade[]>('/investor/trades', 8000)
  const [error, setError] = useState('')
  const [selectedOrder, setSelectedOrder] = useState<Order | null>(null)
  const [confirmingCancel, setConfirmingCancel] = useState(false)
  const [busy, setBusy] = useState(false)

  async function cancel(orderId: number) {
    if (busy) return
    setError('')
    setBusy(true)
    try {
      await api.post(`/investor/orders/${orderId}/cancel`)
      await refreshUser()
      await Promise.all([orders.reload(), trades.reload()])
      setSelectedOrder(null)
      setConfirmingCancel(false)
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not cancel.')
    } finally {
      setBusy(false)
    }
  }

  if (orders.loading || orders.data === null || trades.loading || trades.data === null) return <Loading />

  const { active, history } = splitOrders(orders.data)
  const executions = trades.data ?? []

  return (
    <>
      <ErrorNote message={error && !selectedOrder ? error : ''} />

      <Card title={`Active orders (${active.length})`} icon={Clock3} className="task-orders-card">
        {active.length === 0 ? <Empty text="No active orders." /> : (
          <>
            <ul className="task-orders-mobile" aria-label="Active orders">
              {active.map(order => (
                <li key={order.id}>
                  <div className="task-orders-mobile-head">
                    <div>
                      <b>{order.symbol}</b>
                      <span>#{order.id} · {order.side} {order.type}</span>
                      <time className="task-orders-mobile-placed" dateTime={order.createdAt}>Placed {when(order.createdAt)}</time>
                    </div>
                    <Badge text={order.status === 'PartiallyFilled' ? 'Partially filled' : order.status} />
                  </div>
                  <div className="task-orders-mobile-action">
                    <p><small>Remaining</small><strong>{remainingShares(order)} shares</strong></p>
                    <button
                      type="button"
                      className="btn btn-ghost"
                      aria-label={`Manage order ${order.id}`}
                      onClick={() => { setSelectedOrder(order); setConfirmingCancel(false) }}
                    >
                      Manage
                    </button>
                  </div>
                </li>
              ))}
            </ul>
            <div className="task-orders-desktop">
              <table className="w-full">
                <thead>
                  <tr>
                    <th className="th">Order</th><th className="th">Price</th>
                    <th className="th text-right">Shares</th><th className="th text-right">Filled</th>
                    <th className="th text-right">Remaining</th><th className="th">Status</th>
                    <th className="th">Placed</th><th className="th text-right">Manage</th>
                  </tr>
                </thead>
                <tbody>
                  {active.map(order => (
                    <tr key={order.id}>
                      <td className="td">
                        <span className="font-semibold">{order.symbol}</span>
                        <span className="block text-xs text-gray-500">#{order.id} · {order.side} {order.type}</span>
                      </td>
                      <td className="td">{order.type === 'Limit' ? num(order.limitPrice) : 'Market'}</td>
                      <td className="td text-right">{order.quantity}</td>
                      <td className="td text-right">{order.filledQuantity}</td>
                      <td className="td text-right font-semibold">{remainingShares(order)}</td>
                      <td className="td"><Badge text={order.status === 'PartiallyFilled' ? 'Partially filled' : order.status} /></td>
                      <td className="td text-gray-500">{when(order.createdAt)}</td>
                      <td className="td text-right">
                        <button
                          type="button"
                          className="btn btn-ghost"
                          aria-label={`Manage order ${order.id}`}
                          onClick={() => { setSelectedOrder(order); setConfirmingCancel(false) }}
                        >
                          Manage
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
      </Card>

      <Card title="Order history" icon={ScrollText} className="task-orders-card">
        {history.length === 0 ? <Empty text="No filled or cancelled orders yet." /> : (
          <>
            <ul className="task-orders-mobile task-orders-history-mobile" aria-label="Order history">
              {history.map(order => (
                <li key={order.id}>
                  <div className="task-orders-mobile-head">
                    <div>
                      <b>{order.symbol}</b>
                      <span>#{order.id} · {order.side} {order.type}</span>
                      <time className="task-orders-mobile-placed" dateTime={order.createdAt}>Placed {when(order.createdAt)}</time>
                    </div>
                    <Badge text={order.status} />
                  </div>
                  <dl className="task-orders-history-facts">
                    <div><dt>Shares</dt><dd>{order.quantity} shares</dd></div>
                    <div><dt>Filled</dt><dd>{order.filledQuantity} shares</dd></div>
                    <div><dt>Not filled</dt><dd>{remainingShares(order)} shares</dd></div>
                    <div><dt>Price</dt><dd>{order.type === 'Limit' ? num(order.limitPrice) : 'Market'}</dd></div>
                  </dl>
                </li>
              ))}
            </ul>
            <div className="task-orders-history-desktop">
              <table className="w-full">
                <thead>
                  <tr>
                    <th className="th">Order</th><th className="th">Price</th>
                    <th className="th text-right">Shares</th><th className="th text-right">Filled</th>
                    <th className="th text-right">Not filled</th><th className="th">Status</th><th className="th">Placed</th>
                  </tr>
                </thead>
                <tbody>
                  {history.map(order => (
                    <tr key={order.id}>
                      <td className="td">
                        <span className="font-semibold">{order.symbol}</span>
                        <span className="block text-xs text-gray-500">#{order.id} · {order.side} {order.type}</span>
                      </td>
                      <td className="td">{order.type === 'Limit' ? num(order.limitPrice) : 'Market'}</td>
                      <td className="td text-right">{order.quantity}</td>
                      <td className="td text-right">{order.filledQuantity}</td>
                      <td className="td text-right">{remainingShares(order)}</td>
                      <td className="td"><Badge text={order.status} /></td>
                      <td className="td text-gray-500">{when(order.createdAt)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
      </Card>

      <Card title="Executions" icon={CircleDollarSign} className="task-orders-card">
        {executions.length === 0 ? <Empty text="No executions yet." /> : (
          <div className="overflow-x-auto">
            <table className="w-full">
              <thead>
                <tr>
                  <th className="th">Execution</th><th className="th">Stock</th>
                  <th className="th text-right">Shares</th><th className="th text-right">Price</th>
                  <th className="th text-right">Value</th><th className="th">Side</th><th className="th">Time</th>
                </tr>
              </thead>
              <tbody>
                {executions.map(trade => (
                  <tr key={trade.id}>
                    <td className="td text-gray-500">#{trade.id}</td>
                    <td className="td font-semibold">{trade.symbol}</td>
                    <td className="td text-right">{trade.quantity}</td>
                    <td className="td text-right">{num(trade.price)}</td>
                    <td className="td text-right">{num(trade.totalValue)}</td>
                    <td className={`td ${trade.sellerName === (user?.fullName ?? '') ? 'down' : 'up'}`}>
                      {trade.sellerName === (user?.fullName ?? '') ? 'Sold' : 'Bought'}
                    </td>
                    <td className="td text-gray-500">{when(trade.tradedAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        <p className="mt-2 text-xs text-gray-400">Execution IDs are provided by the trade feed; order IDs are not included in this API response. Values are in {currency.code}.</p>
      </Card>

      {selectedOrder && (
        <AccessibleDialog
          title={confirmingCancel ? 'Confirm cancellation' : `Manage order #${selectedOrder.id}`}
          close={() => { setSelectedOrder(null); setConfirmingCancel(false) }}
          focusKey={confirmingCancel ? 'cancel-confirmation' : 'manage-order'}
        >
          {confirmingCancel ? (
            <>
              <p>Cancel the remaining {remainingShares(selectedOrder)} shares of {selectedOrder.symbol} order #{selectedOrder.id}?</p>
              <p className="mt-2 text-sm text-gray-600">{selectedOrder.filledQuantity} shares already filled will remain in Executions.</p>
              {error && <p className="mt-2 text-sm text-red-700" role="alert">{error}</p>}
              <div className="task-dialog-actions">
                <button type="button" className="btn btn-ghost" data-dialog-focus onClick={() => { setConfirmingCancel(false); setError('') }}>Back to order</button>
                <button type="button" className="btn btn-danger" disabled={busy} onClick={() => void cancel(selectedOrder.id)}>
                  <X size={14} /> {busy ? 'Cancelling…' : 'Confirm cancellation'}
                </button>
              </div>
            </>
          ) : (
            <>
              <p className="task-profile-name">{selectedOrder.symbol} · {selectedOrder.side} {selectedOrder.type}</p>
              <dl className="task-order-facts">
                <div><dt>Shares ordered</dt><dd>{selectedOrder.quantity}</dd></div>
                <div><dt>Already filled</dt><dd>{selectedOrder.filledQuantity}</dd></div>
                <div><dt>Remaining shares</dt><dd>{remainingShares(selectedOrder)}</dd></div>
                <div><dt>Price</dt><dd>{selectedOrder.type === 'Limit' ? num(selectedOrder.limitPrice) : 'Market'}</dd></div>
              </dl>
              <div className="task-dialog-actions">
                <button type="button" className="btn btn-ghost" data-dialog-focus onClick={() => setSelectedOrder(null)}>Close</button>
                <button type="button" className="btn btn-danger" onClick={() => setConfirmingCancel(true)}>Review cancellation</button>
              </div>
            </>
          )}
        </AccessibleDialog>
      )}
    </>
  )
}
