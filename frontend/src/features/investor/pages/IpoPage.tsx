import { useEffect, useReducer, useRef } from 'react'
import { Link } from '@tanstack/react-router'
import { Eye, Send } from 'lucide-react'
import type { Ipo } from '../../../shared/api/types'
import { useApp } from '../../../shared/lib/appContext'
import { useLiveData } from '../../../shared/lib/useLiveData'
import { day, money, when } from '../../../shared/lib/format'
import { Loading } from '../../../shared/ui/parts'
import { ipoIndexReducer, ipoPage, type IpoTab } from '../ipoOffering'
import '../ipo-offering.css'

// Investor IPO offering index: current, upcoming and results tabs with ten offerings per
// page. Each row opens its full details in place; Apply and View open the existing
// separate application page for that IPO.

const tabs: { key: IpoTab; label: string; empty: string }[] = [
  { key: 'current', label: 'Current IPOs', empty: 'No IPOs are open for applications right now.' },
  { key: 'upcoming', label: 'Upcoming', empty: 'No verified IPOs are waiting for their opening date.' },
  { key: 'results', label: 'Allotted / Not allotted', empty: 'No IPOs have finished allotment yet.' },
]

function iposForTab(ipos: Ipo[], tab: IpoTab): Ipo[] {
  if (tab === 'current') return ipos.filter((ipo) => ipo.status === 'Open')
  if (tab === 'upcoming') return ipos.filter((ipo) => ipo.status === 'Upcoming')
  return ipos.filter((ipo) => ipo.status === 'Allotted' || ipo.status === 'Closed')
}

function summaryFor(ipo: Ipo): string {
  if (ipo.status === 'Upcoming') return `Opens ${day(ipo.openDate)}`
  if (ipo.status === 'Open') {
    return ipo.myApplicationStatus === '' ? 'Open for applications' : `Application: ${ipo.myApplicationStatus}`
  }
  if (ipo.status === 'Closed') return 'Closed without allotment'
  if (ipo.myApplicationStatus === 'Allotted') return `${ipo.mySharesAllotted.toLocaleString('en-US')} shares allotted to you`
  if (ipo.myApplicationStatus === 'NotAllotted') return 'No shares allotted to you'
  return 'Allotted'
}

export default function IpoPage() {
  const ipos = useLiveData<Ipo[]>('/investor/ipos', 8000)
  const [index, dispatch] = useReducer(ipoIndexReducer, { tab: 'current' as IpoTab, page: 0 })
  const headingRef = useRef<HTMLHeadingElement>(null)

  const all = ipos.data ?? []
  const byTab: Record<IpoTab, Ipo[]> = {
    current: iposForTab(all, 'current'),
    upcoming: iposForTab(all, 'upcoming'),
    results: iposForTab(all, 'results'),
  }
  const counts = {
    current: byTab.current.length,
    upcoming: byTab.upcoming.length,
    results: byTab.results.length,
  }
  const list = byTab[index.tab]
  const currentPage = ipoPage(list, index.page)
  const activeTab = tabs.find((item) => item.key === index.tab)!

  // A poll can shrink the active list. Keep the stored page in bounds so it does not
  // jump back to an old page if the list grows again later.
  useEffect(() => {
    dispatch({ type: 'clamp', total: list.length })
  }, [list.length])

  if (ipos.loading || ipos.data === null) return <Loading />

  function selectTab(tab: IpoTab) {
    dispatch({ type: 'tab', tab })
  }

  function turn(direction: -1 | 1) {
    const next = currentPage.page + direction
    if (next < 0 || next >= currentPage.pageCount) return
    dispatch({ type: 'page', page: next, total: list.length })
    headingRef.current?.scrollIntoView({ block: 'start' })
    headingRef.current?.focus({ preventScroll: true })
  }

  return (
    <div className="ipo-index">
      <header className="ipo-head">
        <span className="ipo-kicker">Stock Playground / Investor</span>
        <h1>Offering index</h1>
        <p>IPO listings · Virtual rupees</p>
      </header>

      <div className="ipo-layout">
        <nav className="ipo-tabs" aria-label="IPO categories">
          {tabs.map(({ key, label }) => (
            <button key={key} type="button" aria-pressed={index.tab === key} onClick={() => selectTab(key)}>
              {label} <span>{counts[key]}</span>
            </button>
          ))}
        </nav>

        <section className="ipo-panel" aria-labelledby="ipo-heading">
          <div className="ipo-top">
            <h2 id="ipo-heading" ref={headingRef} tabIndex={-1}>{activeTab.label}</h2>
            <output aria-live="polite">{currentPage.rangeLabel}</output>
          </div>

          {list.length === 0 ? (
            <p className="ipo-empty">{activeTab.empty}</p>
          ) : (
            <>
              <ul className="ipo-list" aria-labelledby="ipo-heading">
                {currentPage.items.map((ipo) => <IpoRow key={ipo.id} ipo={ipo} />)}
              </ul>
              <footer className="ipo-footer">
                <small>{currentPage.pageLabel}</small>
                <div className="ipo-pager">
                  <button type="button" disabled={!currentPage.hasPrevious} onClick={() => turn(-1)}>← Previous</button>
                  <button type="button" disabled={!currentPage.hasNext} onClick={() => turn(1)}>Next →</button>
                </div>
              </footer>
            </>
          )}
        </section>
      </div>
    </div>
  )
}

function IpoRow({ ipo }: { ipo: Ipo }) {
  const { currency } = useApp()
  const viewing = ipo.myApplicationStatus !== ''
  const actionTitle = viewing ? 'View my application' : 'Apply for this IPO'
  const formattedSharesOffered = ipo.totalShares.toLocaleString('en-US')
  const formattedSharesApplied = ipo.sharesApplied.toLocaleString('en-US')

  return (
    <li className="ipo-row">
      <div>
        <span className="ipo-symbol">{ipo.symbol}</span>
        <h3>{ipo.companyName}</h3>
        <p className="ipo-sub">{money(ipo.pricePerShare, currency.symbol)} / share · {summaryFor(ipo)}</p>
      </div>

      {ipo.status === 'Open' && (
        <div className="ipo-actions">
          <Link
            to="/investor/ipo/$ipoId/apply"
            params={{ ipoId: String(ipo.id) }}
            className={`ipo-action ${viewing ? 'ipo-action-view' : 'ipo-action-apply'}`}
            title={actionTitle}
            aria-label={`${actionTitle}: ${ipo.companyName}`}
          >
            {viewing ? <Eye size={15} aria-hidden="true" /> : <Send size={15} aria-hidden="true" />}
            {viewing ? 'View' : 'Apply'}
          </Link>
        </div>
      )}

      <details className="ipo-details">
        <summary aria-label={`IPO details: ${ipo.companyName}`}>
          <span className="ipo-details-mark" aria-hidden="true" />
          Details
        </summary>
        <div className="ipo-facts">
          {(ipo.description || ipo.sector) && <p>{ipo.description || ipo.sector}</p>}
          <dl>
            <dt>IPO status</dt>
            <dd>{ipo.status}</dd>
            <dt>Sector</dt>
            <dd>{ipo.sector}</dd>
            <dt>Price per share</dt>
            <dd>{money(ipo.pricePerShare, currency.symbol)}</dd>
            <dt>Shares offered</dt>
            <dd>{formattedSharesOffered}</dd>
            <dt>Shares applied for</dt>
            <dd>{formattedSharesApplied}</dd>
            {ipo.status === 'Upcoming' ? (
              <>
                <dt>Opens on</dt>
                <dd>{day(ipo.openDate)}</dd>
              </>
            ) : (
              <>
                <dt>Opened</dt>
                <dd>{when(ipo.openedAt)}</dd>
              </>
            )}
            {ipo.allottedAt && (
              <>
                <dt>Allotted on</dt>
                <dd>{when(ipo.allottedAt)}</dd>
              </>
            )}
            {(ipo.contactEmail || ipo.contactPhone) && (
              <>
                <dt>Company contact</dt>
                <dd>{[ipo.contactEmail, ipo.contactPhone].filter(Boolean).join(' · ')}</dd>
              </>
            )}
            {ipo.myApplicationStatus && (
              <>
                <dt>Your application</dt>
                <dd>
                  {ipo.mySharesRequested.toLocaleString('en-US')} shares ·{' '}
                  {ipo.myApplicationStatus === 'NotAllotted' ? 'Not allotted' : ipo.myApplicationStatus}
                </dd>
                {ipo.status === 'Allotted' && (
                  <>
                    <dt>Shares allotted to you</dt>
                    <dd>{ipo.mySharesAllotted.toLocaleString('en-US')}</dd>
                  </>
                )}
              </>
            )}
          </dl>

          {ipo.status === 'Upcoming' && (
            <p className="ipo-note ipo-note-upcoming">
              Verified by the exchange. Applications open on {day(ipo.openDate)}.
            </p>
          )}
          {ipo.status === 'Closed' && (
            <p className="ipo-note ipo-note-closed">
              This IPO was closed without allotment. Applicants were refunded.
            </p>
          )}
          {ipo.status === 'Allotted' && ipo.myApplicationStatus && (
            <p className="ipo-note">
              {ipo.myApplicationStatus === 'Allotted'
                ? `You were allotted ${ipo.mySharesAllotted.toLocaleString('en-US')} shares.`
                : 'You were not allotted shares in this IPO.'}
            </p>
          )}
        </div>
      </details>
    </li>
  )
}
