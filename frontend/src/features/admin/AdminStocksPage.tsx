import { useState } from 'react'
import { Building2, Plus, ListOrdered } from 'lucide-react'
import { api } from '../../shared/api/client'
import type { Stock } from '../../shared/api/types'
import { useApp } from '../../shared/lib/appContext'
import { useLiveData } from '../../shared/lib/useLiveData'
import { changeClass, num } from '../../shared/lib/format'
import { Card, Empty, ErrorNote, InfoNote, Loading } from '../../shared/ui/parts'

// Admin: list a new company directly (without an IPO) and see all stocks.

export default function AdminStocksPage() {
  const { currency } = useApp()
  const stocks = useLiveData<Stock[]>('/market/stocks', 5000)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')

  async function create(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setError('')
    setMessage('')
    try {
      const result = await api.post<Stock>('/admin/stocks', {
        symbol: form.get('symbol'),
        companyName: form.get('companyName'),
        sector: form.get('sector'),
        openingPrice: Number(form.get('openingPrice')),
        totalShares: Number(form.get('totalShares')),
      })
      setMessage(`${result.companyName} (${result.symbol}) is now listed.`)
      event.currentTarget.reset()
      await stocks.reload()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not add the stock.')
    }
  }

  if (stocks.loading || stocks.data === null) return <Loading />

  return (
    <>
      <ErrorNote message={error} />
      <InfoNote message={message} />

      <Card title="List a company directly" icon={Plus}>
        <form onSubmit={create} className="grid grid-cols-1 md:grid-cols-5 gap-4">
          <div>
            <label className="label">Symbol</label>
            <input name="symbol" className="input" placeholder="ABCD" required />
          </div>
          <div className="md:col-span-2">
            <label className="label">Company name</label>
            <input name="companyName" className="input" required />
          </div>
          <div>
            <label className="label">Sector</label>
            <input name="sector" className="input" required />
          </div>
          <div>
            <label className="label">Opening price</label>
            <input name="openingPrice" type="number" step="0.01" min={0.01} className="input" required />
          </div>
          <div>
            <label className="label">Total shares</label>
            <input name="totalShares" type="number" min={1} className="input" required />
          </div>
          <div className="md:col-span-4 self-end">
            <p className="text-xs text-gray-500">Prices are in {currency.code}.</p>
          </div>
          <div className="self-end">
            <button className="btn btn-primary w-full"><Building2 size={15} /> List company</button>
          </div>
        </form>
      </Card>

      <Card title="Listed stocks" icon={ListOrdered}>
        {(stocks.data ?? []).length === 0 ? <Empty text="No stocks listed yet." /> : (
          <table className="w-full">
            <thead>
              <tr>
                <th className="th">Symbol</th><th className="th">Company</th><th className="th">Sector</th>
                <th className="th text-right">Price</th><th className="th text-right">Change</th><th className="th text-right">Total shares</th>
              </tr>
            </thead>
            <tbody>
              {(stocks.data ?? []).map((s) => (
                <tr key={s.id}>
                  <td className="td font-semibold">{s.symbol}</td>
                  <td className="td text-gray-600">{s.companyName}</td>
                  <td className="td text-gray-500">{s.sector}</td>
                  <td className="td text-right">{num(s.currentPrice)}</td>
                  <td className={`td text-right ${changeClass(s.changePercent)}`}>{num(s.changePercent)}%</td>
                  <td className="td text-right">{s.totalShares}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
    </>
  )
}
