import { Briefcase, Coins, Newspaper, PieChart, TrendingUp, Wallet as WalletIcon } from 'lucide-react'
import { useApp } from '../../../shared/lib/appContext'
import { useLiveData } from '../../../shared/lib/useLiveData'
import { changeClass, money, num, when } from '../../../shared/lib/format'
import { Card, Empty, Loading, StatRow } from '../../../shared/ui/parts'
import type { NewsItem, Portfolio, Stock, Wallet } from '../../../shared/api/types'

// The investor's home page: total worth, holdings, market movers and latest news.

export default function InvestorDashboard() {
  const { currency } = useApp()
  const portfolio = useLiveData<Portfolio>('/investor/portfolio', 8000)
  const wallet = useLiveData<Wallet>('/investor/wallet', 8000)
  const stocks = useLiveData<Stock[]>('/market/stocks', 5000)
  const news = useLiveData<NewsItem[]>('/market/news', 15000)

  if (portfolio.loading || portfolio.data === null || stocks.loading || stocks.data === null || wallet.loading || wallet.data === null) return <Loading />

  const holdings = portfolio.data?.holdings ?? []
  const sharesValue = holdings.reduce((sum, h) => sum + h.currentValue, 0)
  const cash = wallet.data?.balance ?? 0
  const movers = [...(stocks.data ?? [])].sort((a, b) => Math.abs(b.changePercent) - Math.abs(a.changePercent)).slice(0, 5)

  return (
    <>
      <StatRow
        featuredFirst
        items={[
          { label: 'Total worth', value: money(cash + sharesValue, currency.symbol), icon: WalletIcon },
          { label: 'Shares value', value: money(sharesValue, currency.symbol), icon: PieChart },
          { label: 'Cash in wallet', value: money(cash, currency.symbol), icon: Coins },
          {
            label: 'Profit / loss',
            value: money(portfolio.data?.totalProfitLoss ?? 0, currency.symbol),
            hint: portfolio.data.salesWithoutCostBasis ? 'Excludes sales with unknown purchase cost' : 'Realized and unrealized',
            icon: TrendingUp,
          },
        ]}
      />

      <div className="grid grid-cols-1 xl:grid-cols-3 gap-6">
        <Card title="Your holdings" icon={Briefcase} className="dashboard-holdings-card xl:col-span-2">
          {holdings.length === 0 ? <Empty text="You do not own any shares yet. Try the Market or IPO pages." /> : (
            <>
              <ul className="dashboard-holdings-mobile grid gap-2 sm:hidden" aria-label="Dashboard holdings">
                {holdings.map(h => (
                  <li key={h.stockId} className="dashboard-holding-mobile">
                    <div className="dashboard-holding-head"><b>{h.symbol}</b><span>{h.companyName}</span></div>
                    <div className="dashboard-holding-summary">
                      <p><small>Shares</small><strong>{h.quantity} shares</strong></p>
                      <p><small>Value</small><strong>{num(h.currentValue)}</strong></p>
                    </div>
                    <p className="dashboard-holding-pnl"><span>Profit / loss</span><strong className={changeClass(h.profitLoss)}>{num(h.profitLoss)}</strong></p>
                    <details className="dashboard-holding-details">
                      <summary>Price details</summary>
                      <dl><div><dt>Avg buy</dt><dd>{num(h.averageBuyPrice)}</dd></div><div><dt>Now</dt><dd>{num(h.currentPrice)}</dd></div></dl>
                    </details>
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
                        <td className="td font-medium">{h.symbol}</td>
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

        <Card title="Market movers" icon={TrendingUp}>
          <ul className="space-y-3">
            {movers.map((s) => (
              <li key={s.id} className="flex items-center justify-between text-sm">
                <span className="font-medium">{s.symbol}</span>
                <span className="text-gray-500">{num(s.currentPrice)}</span>
                <span className={changeClass(s.changePercent)}>{s.changePercent > 0 ? '+' : ''}{num(s.changePercent)}%</span>
              </li>
            ))}
          </ul>
        </Card>
      </div>

      <Card title="Latest news" icon={Newspaper}>
        {(news.data ?? []).length === 0 ? <Empty text="No news yet." /> : (
          <ul className="space-y-2">
            {(news.data ?? []).slice(0, 8).map((item, index) => (
              <li key={index} className="flex items-start justify-between gap-4 text-sm">
                <span className="text-gray-700">{item.headline}</span>
                <span className="shrink-0 text-xs text-gray-400">{when(item.createdAt)}</span>
              </li>
            ))}
          </ul>
        )}
      </Card>
    </>
  )
}
