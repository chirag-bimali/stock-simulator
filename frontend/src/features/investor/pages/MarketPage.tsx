import { ArrowUpDown, BookOpen, Building2, CandlestickChart } from 'lucide-react'
import { useState } from 'react'
import { api } from '../../../shared/api/client'
import type { OrderBook, Stock } from '../../../shared/api/types'
import { useApp } from '../../../shared/lib/appContext'
import { useLiveData } from '../../../shared/lib/useLiveData'
import { changeClass, num } from '../../../shared/lib/format'
import { Card, Empty, ErrorNote, InfoNote, Loading } from '../../../shared/ui/parts'
import { CandleChart, type Candle } from '../../../shared/ui/CandleChart'

// Market page: all listed stocks on the left, a trade panel and order book on the right.

export default function MarketPage() {
  const stocks = useLiveData<Stock[]>('/market/stocks', 4000)
  const [selectedId, setSelectedId] = useState<number | null>(null)
  const [search, setSearch] = useState('')

  const list = (stocks.data ?? []).filter((s) =>
    `${s.symbol} ${s.companyName}`.toLowerCase().includes(search.toLowerCase()))
  const selected = (stocks.data ?? []).find((s) => s.id === selectedId) ?? null

  if (stocks.loading || stocks.data === null) return <Loading />

  return (
    <div className="grid grid-cols-1 xl:grid-cols-3 gap-6">
      <div className="xl:col-span-2 space-y-6">
        <Card
          title="Listed stocks"
          icon={Building2}
          action={<input className="input w-48" placeholder="Search symbol or name" value={search} onChange={(e) => setSearch(e.target.value)} />}
        >
          {list.length === 0 ? <Empty text="No stocks match your search." /> : (
            <table className="w-full">
              <thead>
                <tr>
                  <th className="th">Symbol</th><th className="th">Company</th><th className="th text-right">Price</th>
                  <th className="th text-right">Change</th><th className="th text-right">Volume</th>
                </tr>
              </thead>
              <tbody>
                {list.map((s) => (
                  <tr
                    key={s.id}
                    onClick={() => setSelectedId(s.id)}
                    className={`cursor-pointer hover:bg-gray-50 ${selectedId === s.id ? 'bg-indigo-50' : ''}`}
                  >
                    <td className="td font-semibold">{s.symbol}</td>
                    <td className="td text-gray-600">{s.companyName}</td>
                    <td className="td text-right">{num(s.currentPrice)}</td>
                    <td className={`td text-right ${changeClass(s.changePercent)}`}>
                      {s.changePercent > 0 ? '+' : ''}{num(s.changePercent)}%
                    </td>
                    <td className="td text-right text-gray-500">{s.volumeToday}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>

        {selected && <PriceCard stock={selected} />}
      </div>

      <div className="space-y-6">
        <TradeCard stock={selected} onTraded={stocks.reload} />
        <OrderBookCard stockId={selected?.id ?? null} />
      </div>
    </div>
  )
}

/** Candlestick price chart for the selected stock: one candle every 30 seconds. */
function PriceCard({ stock }: { stock: Stock }) {
  const candles = useLiveData<Candle[]>(`/market/stocks/${stock.id}/candles?seconds=30&count=60`, 4000)
  return (
    <Card title={`${stock.symbol} candlestick chart (30-second candles)`} icon={CandlestickChart}>
      <CandleChart candles={candles.data ?? []} />
      <p className="mt-2 text-xs text-gray-500">{stock.companyName} - {stock.sector}</p>
    </Card>
  )
}

/** The form where an investor places a buy or sell order. */
function TradeCard({ stock, onTraded }: { stock: Stock | null; onTraded: () => Promise<void> }) {
  const { currency, refreshUser } = useApp()
  const [message, setMessage] = useState('')
  const [error, setError] = useState('')

  if (!stock) {
    return (
      <Card title="Place an order" icon={ArrowUpDown}>
        <Empty text="Click a stock in the list to place an order." />
      </Card>
    )
  }

  async function placeOrder(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!stock) return
    const form = new FormData(event.currentTarget)
    setError('')
    setMessage('')
    try {
      const result = await api.post<{ message: string }>('/investor/orders', {
        stockId: stock.id,
        side: form.get('side'),
        type: form.get('type'),
        quantity: Number(form.get('quantity')),
        limitPrice: Number(form.get('limitPrice')) || 0,
      })
      setMessage(result.message)
      await refreshUser()
      await onTraded()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Order failed.')
    }
  }

  return (
    <Card title={`Trade ${stock.symbol}`} icon={ArrowUpDown}>
      <form onSubmit={placeOrder} className="space-y-3" key={stock.id}>
        <div>
          <label className="label">Side</label>
          <select name="side" className="input">
            <option value="Buy">Buy</option>
            <option value="Sell">Sell</option>
          </select>
        </div>
        <div>
          <label className="label">Order type</label>
          <select name="type" className="input">
            <option value="Limit">Limit (name your price)</option>
            <option value="Market">Market (take the best price now)</option>
          </select>
        </div>
        <div>
          <label className="label">Quantity</label>
          <input name="quantity" type="number" min={1} defaultValue={10} className="input" required />
        </div>
        <div>
          <label className="label">Limit price ({currency.symbol})</label>
          <input name="limitPrice" type="number" step="0.01" min={0} defaultValue={stock.currentPrice} className="input" />
          <p className="mt-1 text-xs text-gray-500">Ignored for market orders.</p>
        </div>
        <ErrorNote message={error} />
        <InfoNote message={message} />
        <button className="btn btn-primary w-full"><ArrowUpDown size={15} /> Place order</button>
      </form>
    </Card>
  )
}

/** The waiting buy and sell orders for one stock. */
function OrderBookCard({ stockId }: { stockId: number | null }) {
  const book = useLiveData<OrderBook>(`/market/stocks/${stockId ?? 0}/orderbook`, 4000)

  if (!stockId) {
    return (
      <Card title="Order book" icon={BookOpen}>
        <Empty text="Choose a stock to see its order book." />
      </Card>
    )
  }

  return (
    <Card title={`Order book - ${book.data?.symbol ?? ''}`} icon={BookOpen}>
      {!book.data ? <Empty text="Loading order book..." /> : (
        <div className="grid grid-cols-2 gap-4 text-sm">
          <div>
            <p className="mb-1 font-semibold text-emerald-700">Buyers</p>
            {book.data.buys.length === 0 ? <Empty text="No buyers waiting" /> : book.data.buys.map((level) => (
              <div key={level.price} className="flex justify-between py-1">
                <span className="text-gray-600">{num(level.price)}</span>
                <span>{level.quantity}</span>
              </div>
            ))}
          </div>
          <div>
            <p className="mb-1 font-semibold text-red-700">Sellers</p>
            {book.data.sells.length === 0 ? <Empty text="No sellers waiting" /> : book.data.sells.map((level) => (
              <div key={level.price} className="flex justify-between py-1">
                <span className="text-gray-600">{num(level.price)}</span>
                <span>{level.quantity}</span>
              </div>
            ))}
          </div>
        </div>
      )}
    </Card>
  )
}
