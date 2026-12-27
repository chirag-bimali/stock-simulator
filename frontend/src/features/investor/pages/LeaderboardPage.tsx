import { Trophy } from 'lucide-react'
import type { LeaderboardRow } from '../../../shared/api/types'
import { useApp } from '../../../shared/lib/appContext'
import { useLiveData } from '../../../shared/lib/useLiveData'
import { money } from '../../../shared/lib/format'
import { Card, Empty, Loading } from '../../../shared/ui/parts'

export default function LeaderboardPage() {
  const { user, currency } = useApp()
  const board = useLiveData<LeaderboardRow[]>('/investor/leaderboard', 8000)

  if (board.loading || board.data === null) return <Loading />
  const rows = board.data ?? []

  return (
    <Card title="Investor leaderboard" icon={Trophy}>
      <p className="mb-3 text-sm text-gray-600">Cash includes money held for open buy orders and pending IPO applications. Score is cash plus the current value of shares, minus completed deposits (including sandbox payments).</p>
      {rows.length === 0 ? <Empty text="No investors yet." /> : (
        <table className="w-full">
          <thead>
            <tr>
              <th className="th">#</th><th className="th">Investor</th><th className="th text-right">Cash</th>
              <th className="th text-right">Shares</th><th className="th text-right">Score</th>
            </tr>
          </thead>
          <tbody>
            {rows.map((row, index) => (
              <tr key={row.userId} className={row.userId === user?.id ? 'bg-indigo-50' : ''}>
                <td className="td font-semibold">{index + 1}</td>
                <td className="td">{row.fullName}{row.userId === user?.id ? ' (you)' : ''}</td>
                <td className="td text-right">{money(row.cash, currency.symbol)}</td>
                <td className="td text-right">{money(row.sharesValue, currency.symbol)}</td>
                <td className="td text-right font-semibold">{money(row.score, currency.symbol)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Card>
  )
}
