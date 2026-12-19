import { useState } from 'react'
import { Building2, Check, Pencil, Rocket, Send } from 'lucide-react'
import { api } from '../../shared/api/client'
import type { Ipo } from '../../shared/api/types'
import { useApp } from '../../shared/lib/appContext'
import { useLiveData } from '../../shared/lib/useLiveData'
import { dateInput, day, num } from '../../shared/lib/format'
import { Badge, Card, Empty, ErrorNote, InfoNote, Loading } from '../../shared/ui/parts'

// The company representative's page: apply for an IPO, edit it while it is not verified,
// and follow what the officer decided.

interface FormValues {
  companyName: string
  symbol: string
  sector: string
  description: string
  totalShares: number | string
  pricePerShare: number | string
  proposedOpenDate: string
  contactEmail: string
  contactPhone: string
}

const emptyForm: FormValues = {
  companyName: '', symbol: '', sector: '', description: '',
  totalShares: '', pricePerShare: '', proposedOpenDate: '', contactEmail: '', contactPhone: '',
}

export default function CompanyIpoPage() {
  const { currency } = useApp()
  const applications = useLiveData<Ipo[]>('/company/applications', 6000)
  const [editing, setEditing] = useState<Ipo | null>(null)
  const [formVersion, setFormVersion] = useState(0)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')

  function startEditing(ipo: Ipo) {
    setEditing(ipo)
    setError('')
    setMessage('')
    setFormVersion((v) => v + 1)
  }

  function cancelEditing() {
    setEditing(null)
    setFormVersion((v) => v + 1)
  }

  async function save(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setError('')
    setMessage('')

    const body = {
      companyName: form.get('companyName'),
      symbol: form.get('symbol'),
      sector: form.get('sector'),
      description: form.get('description'),
      totalShares: Number(form.get('totalShares')),
      pricePerShare: Number(form.get('pricePerShare')),
      proposedOpenDate: form.get('proposedOpenDate'),
      contactEmail: form.get('contactEmail'),
      contactPhone: form.get('contactPhone'),
    }

    try {
      if (editing) {
        const result = await api.put<Ipo>(`/company/applications/${editing.id}`, body)
        setMessage(`${result.companyName} (${result.symbol}) updated and sent to the officer for review.`)
      } else {
        const result = await api.post<Ipo>('/company/applications', body)
        setMessage(`${result.companyName} (${result.symbol}) submitted. The exchange officer will review it soon.`)
      }
      setEditing(null)
      setFormVersion((v) => v + 1)
      await applications.reload()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not save the application.')
    }
  }

  if (applications.loading || applications.data === null) return <Loading />

  const list = applications.data ?? []
  const values: FormValues = editing
    ? {
        companyName: editing.companyName,
        symbol: editing.symbol,
        sector: editing.sector,
        description: editing.description,
        totalShares: editing.totalShares,
        pricePerShare: editing.pricePerShare,
        proposedOpenDate: dateInput(editing.proposedOpenDate),
        contactEmail: editing.contactEmail,
        contactPhone: editing.contactPhone,
      }
    : emptyForm

  return (
    <>
      <Card title={editing ? `Edit application - ${editing.symbol}` : 'Apply for an IPO'} icon={editing ? Pencil : Rocket}>
        <p className="mb-4 text-sm text-gray-600">
          Fill in your company details and the opening date you would like. The exchange officer verifies the
          application; once verified it opens to investors on that date.
        </p>

        <form key={`${editing?.id ?? 'new'}-${formVersion}`} onSubmit={save} className="grid grid-cols-1 gap-4 md:grid-cols-3">
          <div className="md:col-span-2">
            <label className="label">Company name</label>
            <input name="companyName" className="input" defaultValue={values.companyName} required />
          </div>
          <div>
            <label className="label">Symbol</label>
            <input name="symbol" className="input" placeholder="ABCD" defaultValue={values.symbol} required />
          </div>
          <div>
            <label className="label">Sector</label>
            <input name="sector" className="input" defaultValue={values.sector} required />
          </div>
          <div>
            <label className="label">Shares on offer</label>
            <input name="totalShares" type="number" min={1} className="input" defaultValue={values.totalShares} required />
          </div>
          <div>
            <label className="label">Price per share ({currency.code})</label>
            <input name="pricePerShare" type="number" min={0.01} step="0.01" className="input" defaultValue={values.pricePerShare} required />
          </div>
          <div>
            <label className="label">Proposed opening date</label>
            <input name="proposedOpenDate" type="date" className="input" defaultValue={values.proposedOpenDate} required />
          </div>
          <div>
            <label className="label">Contact email</label>
            <input name="contactEmail" type="email" className="input" defaultValue={values.contactEmail} />
          </div>
          <div>
            <label className="label">Contact phone</label>
            <input name="contactPhone" className="input" defaultValue={values.contactPhone} />
          </div>
          <div className="md:col-span-3">
            <label className="label">Short description</label>
            <input name="description" className="input" defaultValue={values.description} />
          </div>

          <div className="flex flex-wrap items-center gap-3 md:col-span-3">
            <button className="btn btn-primary">
              {editing ? <Check size={15} /> : <Send size={15} />}
              {editing ? 'Save and send for review' : 'Submit application'}
            </button>
            {editing && (
              <button type="button" className="btn btn-ghost" onClick={cancelEditing}>Cancel edit</button>
            )}
          </div>
        </form>

        <div className="mt-4 space-y-2">
          <ErrorNote message={error} />
          <InfoNote message={message} />
        </div>
      </Card>

      <Card title="My IPO applications" icon={Building2}>
        {list.length === 0 ? <Empty text="You have not applied for an IPO yet. Use the form above." /> : (
          <table className="w-full">
            <thead>
              <tr>
                <th className="th">Company</th><th className="th">Symbol</th><th className="th text-right">Price</th>
                <th className="th text-right">Offered</th><th className="th text-right">Applied</th>
                <th className="th">Opening date</th><th className="th">Status</th><th className="th">Note</th><th className="th"></th>
              </tr>
            </thead>
            <tbody>
              {list.map((ipo) => (
                <tr key={ipo.id}>
                  <td className="td font-medium">{ipo.companyName}</td>
                  <td className="td font-semibold">{ipo.symbol}</td>
                  <td className="td text-right">{num(ipo.pricePerShare)}</td>
                  <td className="td text-right">{ipo.totalShares}</td>
                  <td className="td text-right">{ipo.sharesApplied}</td>
                  <td className="td">{day(ipo.openDate ?? ipo.proposedOpenDate)}</td>
                  <td className="td"><Badge text={ipo.status} /></td>
                  <td className="td max-w-xs truncate text-gray-500" title={ipo.rejectionReason}>
                    {ipo.status === 'Rejected' ? ipo.rejectionReason : ipo.status === 'Allotted' ? `Allotted ${ipo.sharesApplied} applied shares` : '-'}
                  </td>
                  <td className="td text-right">
                    {(ipo.status === 'Submitted' || ipo.status === 'Rejected') && (
                      <button className="btn btn-ghost" onClick={() => startEditing(ipo)}>
                        <Pencil size={14} /> Edit
                      </button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        <p className="mt-2 text-xs text-gray-400">
          You can edit an application while it is Submitted or Rejected. Once the officer verifies it, it becomes read-only for you.
        </p>
      </Card>
    </>
  )
}
