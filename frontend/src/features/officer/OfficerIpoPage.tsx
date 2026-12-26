import { useState } from 'react'
import { Ban, Check, ClipboardCheck, Eye, Play, Rocket, Send, Users, X } from 'lucide-react'
import { api } from '../../shared/api/client'
import type { AllotResult, Ipo, IpoApplicationRow } from '../../shared/api/types'
import { useApp } from '../../shared/lib/appContext'
import { useLiveData } from '../../shared/lib/useLiveData'
import { dateInput, day, money, num, when } from '../../shared/lib/format'
import { Badge, Card, Empty, ErrorNote, InfoNote, Loading } from '../../shared/ui/parts'

// The officer's desk: review IPO applications from companies (verify or reject),
// open a verified IPO early, see who applied, and run the allotment.

// The order the officer wants to see: things needing attention first.
const statusOrder: Record<string, number> = {
  Submitted: 0, Upcoming: 1, Open: 2, Allotted: 3, Closed: 4, Rejected: 5,
}

export default function OfficerIpoPage() {
  const { currency } = useApp()
  const ipos = useLiveData<Ipo[]>('/officer/ipos', 5000)
  const [selectedId, setSelectedId] = useState<number | null>(null)
  const [rejectReason, setRejectReason] = useState('')
  const [applications, setApplications] = useState<{ ipo: Ipo; rows: IpoApplicationRow[] } | null>(null)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')

  if (ipos.loading || ipos.data === null) return <Loading />

  const list = [...(ipos.data ?? [])].sort(
    (a, b) => (statusOrder[a.status] ?? 9) - (statusOrder[b.status] ?? 9),
  )
  const selected = list.find((ipo) => ipo.id === selectedId) ?? null

  function pick(ipo: Ipo | null) {
    setSelectedId(ipo?.id ?? null)
    setRejectReason('')
    setError('')
    setMessage('')
  }

  /** Verifies a submitted application, or saves changes to an upcoming one. */
  async function approve(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!selected) return
    const form = new FormData(event.currentTarget)
    setError('')
    setMessage('')
    try {
      const result = await api.post<Ipo>(`/officer/ipos/${selected.id}/approve`, {
        companyName: form.get('companyName'),
        symbol: form.get('symbol'),
        sector: form.get('sector'),
        description: form.get('description'),
        totalShares: Number(form.get('totalShares')),
        pricePerShare: Number(form.get('pricePerShare')),
        openDate: form.get('openDate'),
      })
      setMessage(result.status === 'Open'
        ? `${result.symbol} is verified and now open for investor applications.`
        : `${result.symbol} is verified and will open on ${day(result.openDate)}.`)
      await ipos.reload()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not verify the application.')
    }
  }

  async function reject() {
    if (!selected) return
    setError('')
    setMessage('')
    if (!rejectReason.trim()) {
      setError('Please write a reason so the company knows what to fix.')
      return
    }
    try {
      const result = await api.post<Ipo>(`/officer/ipos/${selected.id}/reject`, { reason: rejectReason })
      setMessage(`${result.symbol} was rejected and sent back to the company.`)
      pick(null)
      await ipos.reload()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not reject the application.')
    }
  }

  async function release(ipo: Ipo) {
    setError('')
    setMessage('')
    try {
      const result = await api.post<Ipo>(`/officer/ipos/${ipo.id}/release`)
      setMessage(`${result.symbol} is now open for investor applications.`)
      await ipos.reload()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not open the IPO.')
    }
  }

  async function allot(ipo: Ipo) {
    setError('')
    setMessage('')
    try {
      const result = await api.post<AllotResult>(`/officer/ipos/${ipo.id}/allot`)
      setMessage(`${result.symbol}: allotted ${result.sharesAllotted} shares to ${result.allottedInvestors} investor(s), refunded ${money(result.refundedAmount, currency.symbol)}.`)
      await ipos.reload()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Allotment failed.')
    }
  }

  async function close(ipo: Ipo) {
    if (!window.confirm(`Close ${ipo.symbol} without allotment? Every applicant gets their money back.`)) return
    setError('')
    setMessage('')
    try {
      await api.post(`/officer/ipos/${ipo.id}/close`)
      setMessage(`${ipo.symbol} was closed without allotment. Applicants were refunded.`)
      await ipos.reload()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not close the IPO.')
    }
  }

  async function loadApplications(ipo: Ipo) {
    setError('')
    try {
      const rows = await api.get<IpoApplicationRow[]>(`/officer/ipos/${ipo.id}/applications`)
      setApplications({ ipo, rows })
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not load applications.')
    }
  }

  const selectedIsReviewable = selected?.status === 'Submitted' || selected?.status === 'Upcoming'

  function renderRowActions(ipo: Ipo) {
    return <>
      {(ipo.status === 'Submitted' || ipo.status === 'Upcoming') && (
        <button type="button" className="btn btn-ghost" onClick={() => pick(ipo)}>
          <Eye size={15} /> Review
        </button>
      )}
      {ipo.status === 'Open' && (
        <>
          <button type="button" className="btn btn-primary" onClick={() => allot(ipo)} disabled={ipo.sharesApplied === 0}>
            <Check size={15} /> Allot
          </button>
          <button type="button" className="btn btn-danger" onClick={() => close(ipo)}>
            <X size={15} /> Close
          </button>
        </>
      )}
      {ipo.status !== 'Submitted' && ipo.status !== 'Upcoming' && ipo.status !== 'Rejected' && (
        <button type="button" className="btn btn-ghost" onClick={() => loadApplications(ipo)}>
          <Users size={15} /> Applicants
        </button>
      )}
    </>
  }

  return (
    <>
      <ErrorNote message={error} />
      <InfoNote message={message} />

      <Card title="IPO applications" icon={ClipboardCheck}>
        {list.length === 0 ? <Empty text="No IPO applications yet. Companies submit them from their own dashboard." /> : (
          <>
            <ul className="officer-ipo-mobile" aria-label="IPO application reviews">
              {list.map(ipo => (
                <li key={ipo.id}>
                  <div className="officer-ipo-mobile-head">
                    <div><b>{ipo.companyName}</b><span>{ipo.symbol}</span></div>
                    <Badge text={ipo.status} />
                  </div>
                  <dl className="officer-ipo-mobile-facts">
                    <div><dt>Price</dt><dd>{num(ipo.pricePerShare)}</dd></div>
                    <div><dt>Offered</dt><dd>{ipo.totalShares.toLocaleString()}</dd></div>
                    <div><dt>Applied</dt><dd>{ipo.sharesApplied.toLocaleString()}</dd></div>
                    <div><dt>Proposed date</dt><dd>{day(ipo.proposedOpenDate)}</dd></div>
                  </dl>
                  <div className="officer-ipo-mobile-actions">{renderRowActions(ipo)}</div>
                </li>
              ))}
            </ul>
            <div className="officer-ipo-desktop">
              <table className="w-full">
                <thead>
                  <tr>
                    <th className="th">Company</th><th className="th">Symbol</th><th className="th">Status</th>
                    <th className="th text-right">Price</th><th className="th text-right">Offered</th>
                    <th className="th text-right">Applied</th><th className="th">Proposed date</th>
                    <th className="th">Opening date</th><th className="th">Submitted</th><th className="th"></th>
                  </tr>
                </thead>
                <tbody>
                  {list.map((ipo) => (
                    <tr key={ipo.id} className={selectedId === ipo.id ? 'bg-indigo-50' : ''}>
                      <td className="td font-medium">{ipo.companyName}</td>
                      <td className="td font-semibold">{ipo.symbol}</td>
                      <td className="td"><Badge text={ipo.status} /></td>
                      <td className="td text-right">{num(ipo.pricePerShare)}</td>
                      <td className="td text-right">{ipo.totalShares}</td>
                      <td className="td text-right">{ipo.sharesApplied}</td>
                      <td className="td">{day(ipo.proposedOpenDate)}</td>
                      <td className="td">{ipo.openDate ? day(ipo.openDate) : '-'}</td>
                      <td className="td text-gray-500">{when(ipo.submittedAt)}</td>
                      <td className="td text-right space-x-2">{renderRowActions(ipo)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
      </Card>

      {selected && selectedIsReviewable && (
        <Card
          title={selected.status === 'Submitted' ? `Review application - ${selected.companyName} (${selected.symbol})` : `Upcoming IPO - ${selected.companyName} (${selected.symbol})`}
          icon={Rocket}
          action={<button className="btn btn-ghost" onClick={() => pick(null)}>Close panel</button>}
        >
          {selected.status === 'Submitted' && selected.description && (
            <p className="mb-4 text-sm text-gray-600">{selected.description}</p>
          )}
          <p className="mb-4 text-xs text-gray-500">
            Contact: {selected.contactEmail || '-'} {selected.contactPhone ? `- ${selected.contactPhone}` : ''}
            {' '}- proposed opening date: {day(selected.proposedOpenDate)}
          </p>

          <form onSubmit={approve} className="grid grid-cols-1 gap-4 md:grid-cols-3">
            <div className="md:col-span-2">
              <label className="label">Company name</label>
              <input name="companyName" className="input" defaultValue={selected.companyName} required />
            </div>
            <div>
              <label className="label">Symbol</label>
              <input name="symbol" className="input" defaultValue={selected.symbol} required />
            </div>
            <div>
              <label className="label">Sector</label>
              <input name="sector" className="input" defaultValue={selected.sector} required />
            </div>
            <div>
              <label className="label">Shares on offer</label>
              <input name="totalShares" type="number" min={1} className="input" defaultValue={selected.totalShares} required />
            </div>
            <div>
              <label className="label">Price per share ({currency.code})</label>
              <input name="pricePerShare" type="number" min={0.01} step="0.01" className="input" defaultValue={selected.pricePerShare} required />
            </div>
            <div>
              <label className="label">Opening date</label>
              <input name="openDate" type="date" className="input" defaultValue={dateInput(selected.openDate ?? selected.proposedOpenDate)} required />
              <p className="mt-1 text-xs text-gray-500">Today or a past date opens the IPO straight away.</p>
            </div>
            <div className="md:col-span-2">
              <label className="label">Short description</label>
              <input name="description" className="input" defaultValue={selected.description} />
            </div>

            <div className="flex flex-wrap items-center gap-3 md:col-span-3">
              <button className="btn btn-primary">
                <Check size={15} />
                {selected.status === 'Submitted' ? 'Verify and schedule' : 'Save changes'}
              </button>
              {selected.status === 'Upcoming' && (
                <button type="button" className="btn btn-ghost" onClick={() => release(selected)}>
                  <Play size={15} /> Open now
                </button>
              )}
            </div>
          </form>

          {selected.status === 'Submitted' && (
            <div className="mt-5 rounded-lg border border-red-100 bg-red-50/50 p-4">
              <p className="text-sm font-semibold text-gray-800">Not ready to verify? Reject it with a reason.</p>
              <div className="mt-2 flex flex-wrap items-start gap-3">
                <input
                  className="input max-w-md flex-1"
                  placeholder="What should the company fix?"
                  value={rejectReason}
                  onChange={(e) => setRejectReason(e.target.value)}
                />
                <button type="button" className="btn btn-danger" onClick={reject}>
                  <Ban size={15} /> Reject application
                </button>
              </div>
            </div>
          )}
        </Card>
      )}

      {applications && (
        <Card title={`Applicants for ${applications.ipo.companyName} (${applications.ipo.symbol})`} icon={Users}>
          {applications.rows.length === 0 ? <Empty text="No one has applied yet." /> : (
            <table className="w-full">
              <thead>
                <tr>
                  <th className="th">Applicant</th><th className="th text-right">Requested</th>
                  <th className="th text-right">Allotted</th><th className="th text-right">Amount held</th>
                  <th className="th">Status</th><th className="th">Applied</th>
                </tr>
              </thead>
              <tbody>
                {applications.rows.map((row) => (
                  <tr key={row.id}>
                    <td className="td">{row.applicant}</td>
                    <td className="td text-right">{row.sharesRequested}</td>
                    <td className="td text-right">{row.sharesAllotted}</td>
                    <td className="td text-right">{num(row.amountPaid)}</td>
                    <td className="td"><Badge text={row.status} /></td>
                    <td className="td text-gray-500">{when(row.appliedAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>
      )}

      <p className="flex items-center gap-2 text-xs text-gray-400">
        <Send size={13} /> Companies submit IPO applications from their dashboard. Verified IPOs open automatically on their opening date.
      </p>
    </>
  )
}
