import { useState } from 'react'
import { Link, useNavigate, useParams } from '@tanstack/react-router'
import { ArrowLeft, Check, FileText, Rocket, Send } from 'lucide-react'
import { api } from '../../../shared/api/client'
import type { Ipo } from '../../../shared/api/types'
import { useApp } from '../../../shared/lib/appContext'
import { useLiveData } from '../../../shared/lib/useLiveData'
import { day, money, num, when } from '../../../shared/lib/format'
import { Badge, Card, Empty, ErrorNote, InfoNote, Loading } from '../../../shared/ui/parts'

// A separate page for applying to one open IPO: it shows the full IPO details and the
// application form (how many shares you want, with the cost worked out as you type).

export default function IpoApplyPage() {
  const { ipoId } = useParams({ from: '/investor/ipo/$ipoId/apply' })
  const { currency, refreshUser } = useApp()
  const navigate = useNavigate()
  const ipos = useLiveData<Ipo[]>('/investor/ipos', 0)
  const [shares, setShares] = useState('100')
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [busy, setBusy] = useState(false)

  if (ipos.loading || ipos.data === null) return <Loading />

  const ipo = (ipos.data ?? []).find((item) => item.id === Number(ipoId))

  // If the IPO is not on the list (wrong id, or it is not open any more), say so clearly.
  if (!ipo) {
    return (
      <Card title="IPO not found" icon={Rocket}>
        <Empty text="This IPO is not open for applications, or the link is wrong." />
        <div className="mt-2 flex justify-center">
          <Link to="/investor/ipo" className="btn btn-ghost"><ArrowLeft size={15} /> Back to IPOs</Link>
        </div>
      </Card>
    )
  }

  const shareCount = Number(shares) || 0
  const cost = shareCount * ipo.pricePerShare
  const canApply = ipo.status === 'Open' && ipo.myApplicationStatus === ''

  async function apply(event: React.FormEvent) {
    event.preventDefault()
    setError('')
    setMessage('')
    setBusy(true)
    try {
      const result = await api.post<Ipo>('/investor/ipos/apply', { ipoId: ipo!.id, sharesRequested: Number(shares) })
      setMessage(`You applied for ${result.mySharesRequested} ${result.symbol} shares. The money is held until allotment.`)
      await refreshUser()
      await ipos.reload()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not apply.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <Link to="/investor/ipo" className="inline-flex items-center gap-1.5 text-sm text-gray-500 hover:text-indigo-600">
        <ArrowLeft size={15} /> Back to IPOs
      </Link>

      <Card title={`${ipo.companyName} (${ipo.symbol})`} icon={Rocket} action={<Badge text={ipo.status} />}>
        <p className="text-sm text-gray-600">{ipo.description || ipo.sector}</p>

        <dl className="mt-4 grid grid-cols-1 gap-y-2 text-sm sm:grid-cols-2 sm:gap-x-10">
          <dt className="text-gray-500">Symbol</dt>
          <dd className="font-semibold sm:text-right">{ipo.symbol}</dd>
          <dt className="text-gray-500">Sector</dt>
          <dd className="sm:text-right">{ipo.sector}</dd>
          <dt className="text-gray-500">Price per share</dt>
          <dd className="sm:text-right">{money(ipo.pricePerShare, currency.symbol)}</dd>
          <dt className="text-gray-500">Shares offered</dt>
          <dd className="sm:text-right">{ipo.totalShares}</dd>
          <dt className="text-gray-500">Shares applied for</dt>
          <dd className="sm:text-right">{ipo.sharesApplied}</dd>
          <dt className="text-gray-500">Opened</dt>
          <dd className="sm:text-right">{when(ipo.openedAt)}</dd>
          {ipo.contactEmail && (
            <>
              <dt className="text-gray-500">Company contact</dt>
              <dd className="sm:text-right">{ipo.contactEmail}{ipo.contactPhone ? ` - ${ipo.contactPhone}` : ''}</dd>
            </>
          )}
        </dl>
      </Card>

      {ipo.myApplicationStatus && (
        <div className="rounded-lg bg-gray-50 p-4 text-sm">
          <p>Your application: <b>{ipo.mySharesRequested}</b> shares - <Badge text={ipo.myApplicationStatus} /></p>
          {ipo.status === 'Allotted' && (
            ipo.myApplicationStatus === 'Allotted'
              ? <p className="mt-1 text-emerald-700">You were allotted <b>{ipo.mySharesAllotted}</b> shares.</p>
              : <p className="mt-1 text-gray-600">You were not allotted shares in this IPO.</p>
          )}
        </div>
      )}

      {canApply && (
        <Card title="Apply for this IPO" icon={FileText}>
          <form onSubmit={apply} className="grid grid-cols-1 gap-4 md:grid-cols-3">
            <div>
              <label className="label" htmlFor="shares">Shares you want</label>
              <input
                id="shares"
                className="input"
                type="number"
                min={1}
                value={shares}
                onChange={(e) => setShares(e.target.value)}
                required
              />
            </div>
            <div className="md:col-span-2 md:self-end">
              <p className="text-sm text-gray-600">
                Cost: <b>{money(cost, currency.symbol)}</b> at {num(ipo.pricePerShare)} per share
              </p>
              <p className="mt-1 text-xs text-gray-500">The money is held from your wallet until the allotment result comes out.</p>
            </div>

            <div className="space-y-2 md:col-span-3">
              <ErrorNote message={error} />
              <InfoNote message={message} />
            </div>

            <div className="flex flex-wrap items-center gap-3 md:col-span-3">
              <button className="btn btn-primary" disabled={busy}>
                <Check size={15} /> {busy ? 'Please wait...' : 'Confirm application'}
              </button>
              <Link to="/investor/ipo" className="btn btn-ghost"><ArrowLeft size={15} /> Cancel</Link>
            </div>
          </form>

          {message && (
            <div className="mt-4">
              <button className="btn btn-ghost" onClick={() => navigate({ to: '/investor/ipo' })}>
                <Send size={15} /> Back to IPOs
              </button>
            </div>
          )}
        </Card>
      )}

      {ipo.status !== 'Open' && !ipo.myApplicationStatus && (
        <Card title="Applications closed" icon={Rocket}>
          <Empty text={ipo.status === 'Upcoming' ? `This IPO opens on ${day(ipo.openDate)}. Come back then to apply.` : 'This IPO is no longer accepting applications.'} />
        </Card>
      )}
    </>
  )
}
