import { ArrowLeftRight, Building2, CircleDollarSign, Newspaper, Users } from 'lucide-react'
import type { DashboardStats, NewsItem } from '../../shared/api/types'
import { useApp } from '../../shared/lib/appContext'
import { useLiveData } from '../../shared/lib/useLiveData'
import { money, when } from '../../shared/lib/format'
import { Card, Empty, Loading, StatRow } from '../../shared/ui/parts'

// Admin home: the whole market at a glance.

export default function AdminOverviewPage() {
  const { currency } = useApp()
  const stats = useLiveData<DashboardStats>('/admin/stats', 5000)
  const news = useLiveData<NewsItem[]>('/market/news', 15000)

  if (stats.loading || stats.data === null) return <Loading />
  const s = stats.data

  return (
    <>
      <StatRow
        items={[
          { label: 'Users', value: String(s?.totalUsers ?? 0), hint: `${s?.totalInvestors ?? 0} investors`, icon: Users },
          { label: 'Listed stocks', value: String(s?.totalStocks ?? 0), hint: `${s?.openIpos ?? 0} open IPO(s)`, icon: Building2 },
          { label: 'Trades today', value: String(s?.tradesToday ?? 0), hint: `${s?.ordersToday ?? 0} orders`, icon: ArrowLeftRight },
          { label: 'Traded value today', value: money(s?.tradedValueToday ?? 0, currency.symbol), hint: `${s?.pendingOrders ?? 0} order(s) waiting in the book`, icon: CircleDollarSign },
        ]}
      />

      <Card title="Latest news" icon={Newspaper}>
        {(news.data ?? []).length === 0 ? <Empty text="No news yet." /> : (
          <ul className="space-y-2">
            {(news.data ?? []).slice(0, 10).map((item, index) => (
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
