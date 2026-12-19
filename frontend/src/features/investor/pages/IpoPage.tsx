import { useState } from 'react'
import { Link } from '@tanstack/react-router'
import { CalendarClock, Rocket, Send, Trophy } from 'lucide-react'
import type { Ipo } from '../../../shared/api/types'
import { useApp } from '../../../shared/lib/appContext'
import { useLiveData } from '../../../shared/lib/useLiveData'
import { day, money, when } from '../../../shared/lib/format'
import { Badge, Card, Empty, Loading } from '../../../shared/ui/parts'

// IPO page: three tabs — current (open for applications), upcoming (verified, waiting for
// their date) and results (allotted or closed). "Apply for this IPO" opens the separate
// application page for that IPO.

type Tab = 'current' | 'upcoming' | 'results'

const tabs: { key: Tab; label: string; icon: typeof Rocket }[] = [
  { key: 'current', label: 'Current IPOs', icon: Rocket },
  { key: 'upcoming', label: 'Upcoming', icon: CalendarClock },
  { key: 'results', label: 'Allotted / Not allotted', icon: Trophy },
]

export default function IpoPage() {
  const ipos = useLiveData<Ipo[]>('/investor/ipos', 8000)
  const [tab, setTab] = useState<Tab>('current')

  if (ipos.loading || ipos.data === null) return <Loading />

  const all = ipos.data ?? []
  const byTab: Record<Tab, Ipo[]> = {
    current: all.filter((ipo) => ipo.status === 'Open'),
    upcoming: all.filter((ipo) => ipo.status === 'Upcoming'),
    results: all.filter((ipo) => ipo.status === 'Allotted' || ipo.status === 'Closed'),
  }
  const list = byTab[tab]
  const activeTab = tabs.find((t) => t.key === tab)!

  return (
    <>
      {/* Tab bar */}
      <div className="flex flex-wrap gap-2 border-b border-gray-200 pb-2">
        {tabs.map(({ key, label, icon: Icon }) => {
          const active = tab === key
          return (
            <button
              key={key}
              onClick={() => setTab(key)}
              className={`btn ${active ? 'btn-primary' : 'btn-ghost'}`}
            >
              <Icon size={15} />
              {label}
              <span className={`rounded-full px-1.5 text-xs ${active ? 'bg-white/20' : 'bg-gray-100 text-gray-600'}`}>
                {byTab[key].length}
              </span>
            </button>
          )
        })}
      </div>

      {list.length === 0 ? (
        <Card title={activeTab.label} icon={activeTab.icon}>
          <Empty text={
            tab === 'current' ? 'No IPOs are open for applications right now.'
            : tab === 'upcoming' ? 'No verified IPOs are waiting for their opening date.'
            : 'No IPOs have finished allotment yet.'
          } />
        </Card>
      ) : (
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
          {list.map((ipo) => <IpoCard key={ipo.id} ipo={ipo} />)}
        </div>
      )}
    </>
  )
}

/** One IPO card. The contents follow the tab: upcoming shows the date, results show the outcome. */
function IpoCard({ ipo }: { ipo: Ipo }) {
  const { currency } = useApp()
  const closedWithoutAllotment = ipo.status === 'Closed'

  return (
    <Card title={`${ipo.companyName} (${ipo.symbol})`} icon={Rocket} action={<Badge text={ipo.status} />}>
      <p className="text-sm text-gray-600">{ipo.description || ipo.sector}</p>
      <dl className="mt-3 grid grid-cols-2 gap-y-2 text-sm">
        <dt className="text-gray-500">Price per share</dt>
        <dd className="text-right">{money(ipo.pricePerShare, currency.symbol)}</dd>
        <dt className="text-gray-500">Shares offered</dt>
        <dd className="text-right">{ipo.totalShares}</dd>
        <dt className="text-gray-500">Shares applied for</dt>
        <dd className="text-right">{ipo.sharesApplied}</dd>
        {ipo.status === 'Upcoming' ? (
          <>
            <dt className="text-gray-500">Opens on</dt>
            <dd className="text-right font-medium text-violet-700">{day(ipo.openDate)}</dd>
          </>
        ) : (
          <>
            <dt className="text-gray-500">Opened</dt>
            <dd className="text-right">{when(ipo.openedAt)}</dd>
          </>
        )}
        {ipo.allottedAt && (
          <>
            <dt className="text-gray-500">Allotted on</dt>
            <dd className="text-right">{when(ipo.allottedAt)}</dd>
          </>
        )}
      </dl>

      {ipo.status === 'Upcoming' && (
        <p className="mt-3 rounded-lg bg-violet-50 p-3 text-sm text-violet-800">
          Verified by the exchange. Applications open on {day(ipo.openDate)}.
        </p>
      )}

      {closedWithoutAllotment && (
        <p className="mt-3 rounded-lg bg-gray-100 p-3 text-sm text-gray-600">
          This IPO was closed without allotment. Applicants were refunded.
        </p>
      )}

      {ipo.myApplicationStatus && (
        <div className="mt-3 rounded-lg bg-gray-50 p-3 text-sm">
          <p>Your application: <b>{ipo.mySharesRequested}</b> shares - <Badge text={ipo.myApplicationStatus} /></p>
          {ipo.status === 'Allotted' && (
            ipo.myApplicationStatus === 'Allotted'
              ? <p className="mt-1 text-emerald-700">You were allotted <b>{ipo.mySharesAllotted}</b> shares.</p>
              : <p className="mt-1 text-gray-600">You were not allotted shares in this IPO.</p>
          )}
        </div>
      )}

      {/* Opens the separate application page for this IPO (it shows details and the form). */}
      {ipo.status === 'Open' && (
        <Link
          to="/investor/ipo/$ipoId/apply"
          params={{ ipoId: String(ipo.id) }}
          className="btn btn-primary mt-4 w-full"
        >
          <Send size={15} /> {ipo.myApplicationStatus === '' ? 'Apply for this IPO' : 'View my application'}
        </Link>
      )}
    </Card>
  )
}
