import { useEffect, useState } from 'react'
import { Coins } from 'lucide-react'
import { api } from '../../shared/api/client'
import { useApp } from '../../shared/lib/appContext'
import { Card, ErrorNote, InfoNote, Loading } from '../../shared/ui/parts'

// Admin: market currency. The simulator uses one base currency everywhere.

export default function AdminSettingsPage() {
  const { currency, applyCurrency } = useApp()
  const [code, setCode] = useState(currency.code)
  const [symbol, setSymbol] = useState(currency.symbol)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [ready, setReady] = useState(false)

  // Read the current setting from the server when the page opens.
  useEffect(() => {
    api.get<{ code: string; symbol: string }>('/admin/currency')
      .then((data) => { setCode(data.code); setSymbol(data.symbol); setReady(true) })
      .catch((problem) => { setError(problem instanceof Error ? problem.message : 'Could not load settings.'); setReady(true) })
  }, [])

  async function save(event: React.FormEvent) {
    event.preventDefault()
    setError('')
    setMessage('')
    try {
      const result = await api.put<{ code: string; symbol: string }>('/admin/currency', { code, symbol })
      applyCurrency(result)
      setMessage(`Market currency is now ${result.code} (${result.symbol}).`)
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not save settings.')
    }
  }

  if (!ready) return <Loading />

  return (
    <Card title="Market currency" icon={Coins}>
      <form onSubmit={save} className="max-w-md space-y-4">
        <div>
          <label className="label">Currency code</label>
          <input className="input" value={code} onChange={(e) => setCode(e.target.value)} required />
        </div>
        <div>
          <label className="label">Currency symbol</label>
          <input className="input" value={symbol} onChange={(e) => setSymbol(e.target.value)} required />
        </div>
        <p className="text-xs text-gray-500">
          Every price and balance is shown in this currency. Nepali rupee (NPR, Rs.) is the default.
        </p>
        <ErrorNote message={error} />
        <InfoNote message={message} />
        <button className="btn btn-primary">Save currency</button>
      </form>
    </Card>
  )
}
