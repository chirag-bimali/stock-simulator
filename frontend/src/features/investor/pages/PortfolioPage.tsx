import { ChartLine, PieChart, TrendingUp, Wallet } from 'lucide-react'
import type { EquityPoint, Portfolio } from '../../../shared/api/types'
import { useApp } from '../../../shared/lib/appContext'
import { useLiveData } from '../../../shared/lib/useLiveData'
import { changeClass, money, num } from '../../../shared/lib/format'
import { Card, Empty, Loading, StatRow } from '../../../shared/ui/parts'

// Portfolio page: holdings, profit/loss, a worth-over-time graph and the watchlist.

export default function PortfolioPage() {
  const { currency } = useApp()
  const portfolio = useLiveData<Portfolio>('/investor/portfolio', 8000)
  const curve = useLiveData<EquityPoint[]>('/investor/equity-curve', 20000)

  if (portfolio.loading || portfolio.data === null) return <Loading />
  const data = portfolio.data
  const holdings = data?.holdings ?? []

  return (
    <>
      <StatRow
        columns={3}
        items={[
          { label: 'Shares value', value: money(data?.totalValue ?? 0, currency.symbol), icon: Wallet },
          { label: 'Realized P&L', value: money(data.realizedProfitLoss, currency.symbol), hint: 'From shares sold', icon: TrendingUp },
          { label: 'Unrealized P&L', value: money(data.unrealizedProfitLoss, currency.symbol), hint: `${num(data.totalProfitLossPercent)}% on current holdings`, icon: TrendingUp },
        ]}
      />
      {data.salesWithoutCostBasis > 0 && <p>Realized P&amp;L excludes {data.salesWithoutCostBasis} historical sale(s) with unknown purchase cost.</p>}

      <Card title="Holdings" icon={PieChart}>
        {holdings.length === 0 ? <Empty text="Nothing here yet. Buy shares or apply for an IPO." /> : (
          <>
            <ul className="portfolio-holdings-mobile grid gap-2 sm:hidden" aria-label="Portfolio holdings">
              {holdings.map(h => (
                <li key={h.stockId} className="portfolio-holding-mobile">
                  <div className="portfolio-holding-mobile-title">
                    <b>{h.symbol}</b><span>{h.companyName}</span>
                  </div>
                  <dl className="portfolio-holding-facts">
                    <div><dt>Qty</dt><dd>{h.quantity}</dd></div>
                    <div><dt>Avg buy</dt><dd>{num(h.averageBuyPrice)}</dd></div>
                    <div><dt>Now</dt><dd>{num(h.currentPrice)}</dd></div>
                    <div><dt>Value</dt><dd>{num(h.currentValue)}</dd></div>
                    <div><dt>Profit / loss</dt><dd className={changeClass(h.profitLoss)}>{num(h.profitLoss)}</dd></div>
                  </dl>
                </li>
              ))}
            </ul>
            <div className="hidden overflow-x-auto sm:block">
              <table className="w-full">
                <thead>
                  <tr>
                    <th className="th">Stock</th><th className="th text-right">Qty</th><th className="th text-right">Avg buy</th>
                    <th className="th text-right">Now</th><th className="th text-right">Value</th><th className="th text-right">Profit / loss</th>
                  </tr>
                </thead>
                <tbody>
                  {holdings.map((h) => (
                    <tr key={h.stockId}>
                      <td className="td"><span className="font-semibold">{h.symbol}</span> <span className="text-gray-500">{h.companyName}</span></td>
                      <td className="td text-right">{h.quantity}</td>
                      <td className="td text-right">{num(h.averageBuyPrice)}</td>
                      <td className="td text-right">{num(h.currentPrice)}</td>
                      <td className="td text-right">{num(h.currentValue)}</td>
                      <td className={`td text-right ${changeClass(h.profitLoss)}`}>{num(h.profitLoss)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
      </Card>

      <Card title="Worth over the last 30 days" icon={ChartLine}>
        <EquityChart points={curve.data ?? []} symbol={currency.symbol} />
      </Card>
    </>
  )
}

function EquityChart({ points, symbol }: { points: EquityPoint[]; symbol: string }) {
  if (points.length < 2) return <Empty text="Not enough history yet." />
  const width = 800
  const height = 180
  const values = points.map((p) => p.value)
  const min = Math.min(...values)
  const max = Math.max(...values)
  const span = max - min || 1
  const coords = points.map((p, index) => {
    const x = (index / (points.length - 1)) * width
    const y = height - ((p.value - min) / span) * (height - 20) - 10
    return `${x.toFixed(1)},${y.toFixed(1)}`
  })

  return (
    <div>
      <svg viewBox={`0 0 ${width} ${height}`} className="w-full h-44" preserveAspectRatio="none">
        <polyline points={coords.join(' ')} fill="none" stroke="#4f46e5" strokeWidth="2" />
      </svg>
      <div className="flex justify-between text-xs text-gray-500">
        <span>Low {money(min, symbol)}</span>
        <span>High {money(max, symbol)}</span>
      </div>
    </div>
  )
}
