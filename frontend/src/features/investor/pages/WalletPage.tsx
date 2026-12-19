import { useEffect, useState } from 'react'
import {
  Landmark, ReceiptText, ScrollText, Smartphone, Wallet as WalletIcon,
} from 'lucide-react'
import { api } from '../../../shared/api/client'
import type { Deposit, EsewaPaymentForm, LedgerEntry, Wallet } from '../../../shared/api/types'
import { useApp } from '../../../shared/lib/appContext'
import { useLiveData } from '../../../shared/lib/useLiveData'
import { money, num, when } from '../../../shared/lib/format'
import { Badge, Card, Empty, ErrorNote, InfoNote, Loading } from '../../../shared/ui/parts'

// Wallet page: add virtual money with an eSewa ePay v2 payment or a mock bank transfer,
// and see all deposits and every ledger entry.

export default function WalletPage() {
  const { currency, refreshUser } = useApp()
  const wallet = useLiveData<Wallet>('/investor/wallet', 8000)
  const ledger = useLiveData<LedgerEntry[]>('/investor/ledger', 8000)
  const [method, setMethod] = useState<'ESewa' | 'BankTransfer'>('ESewa')
  const [amount, setAmount] = useState('5000')
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [busy, setBusy] = useState(false)

  // eSewa sends the shopper back to /investor/wallet?esewa=success&amount=...&ref=...
  // Show the result once, then tidy the address bar.
  useEffect(() => {
    const params = new URLSearchParams(window.location.search)
    const status = params.get('esewa')
    if (!status) return

    if (status === 'success') {
      const paid = Number(params.get('amount') ?? 0)
      setMessage(`Payment successful. ${money(paid, currency.symbol)} was added to your wallet. Reference: ${params.get('ref') ?? ''}`)
    } else {
      setError(params.get('reason') || 'The eSewa payment did not complete. Nothing was added to your wallet.')
    }

    window.history.replaceState({}, '', '/investor/wallet')
    refreshUser()
    wallet.reload()
    ledger.reload()
    // Run only once when the page opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  /** Starts an eSewa ePay v2 payment: the backend signs the form, we post it to eSewa. */
  async function payWithEsewa(event: React.FormEvent) {
    event.preventDefault()
    setError('')
    setMessage('')
    setBusy(true)
    try {
      const payment = await api.post<EsewaPaymentForm>('/investor/wallet/esewa/initiate', {
        amount: Number(amount),
      })

      // eSewa ePay v2 is a plain HTML form POST (no JavaScript SDK needed).
      const form = document.createElement('form')
      form.method = 'POST'
      form.action = payment.formUrl
      Object.entries(payment.fields).forEach(([name, value]) => {
        const input = document.createElement('input')
        input.type = 'hidden'
        input.name = name
        input.value = value
        form.appendChild(input)
      })
      document.body.appendChild(form)
      form.submit()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not start the eSewa payment.')
      setBusy(false)
    }
  }

  /** The simple pretend bank transfer (no gateway involved). */
  async function bankTransfer(event: React.FormEvent) {
    event.preventDefault()
    setError('')
    setMessage('')
    setBusy(true)
    try {
      const result = await api.post<Deposit>('/investor/wallet/deposit', {
        amount: Number(amount),
        method: 'BankTransfer',
      })
      setMessage(`Added ${money(result.amount, currency.symbol)} by bank transfer. Receipt: ${result.referenceId}`)
      await refreshUser()
      await wallet.reload()
      await ledger.reload()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Deposit failed.')
    } finally {
      setBusy(false)
    }
  }

  if (wallet.loading || wallet.data === null) return <Loading />

  return (
    <>
      <div className="card flex flex-col gap-3 p-4 sm:flex-row sm:items-center sm:justify-between sm:p-5">
        <div className="flex items-center gap-3">
          <span className="flex h-11 w-11 items-center justify-center rounded-xl bg-indigo-50 text-indigo-600">
            <WalletIcon size={22} />
          </span>
          <div>
            <p className="text-xs font-semibold uppercase text-gray-500">Virtual cash balance</p>
            <p className="text-2xl font-semibold">{money(wallet.data?.balance ?? 0, currency.symbol)}</p>
          </div>
        </div>
        <p className="text-xs text-gray-500 sm:max-w-xs sm:text-right">
          This is a simulator. Deposits are pretend and no real money moves.
        </p>
      </div>

      <div className="grid grid-cols-1 gap-4 sm:gap-6 xl:grid-cols-2">
        <Card title="Add virtual money" icon={WalletIcon}>
          <div className="mb-4 grid grid-cols-2 gap-3">
            <button
              type="button"
              onClick={() => setMethod('ESewa')}
              className={`btn ${method === 'ESewa' ? 'btn-primary' : 'btn-ghost'}`}
            >
              <Smartphone size={16} /> eSewa
            </button>
            <button
              type="button"
              onClick={() => setMethod('BankTransfer')}
              className={`btn ${method === 'BankTransfer' ? 'btn-primary' : 'btn-ghost'}`}
            >
              <Landmark size={16} /> Bank transfer
            </button>
          </div>

          <form onSubmit={method === 'ESewa' ? payWithEsewa : bankTransfer} className="space-y-3">
            <div>
              <label className="label">Amount ({currency.code})</label>
              <input
                className="input"
                type="number"
                min={1}
                step="0.01"
                value={amount}
                onChange={(e) => setAmount(e.target.value)}
                required
              />
            </div>

            {method === 'ESewa' ? (
              <div className="rounded-lg bg-emerald-50 p-3 text-xs leading-relaxed text-emerald-900">
                <p className="font-semibold">eSewa ePay v2 (test gateway)</p>
                <p className="mt-1">
                  You will be taken to an eSewa-style checkout page. Sign in with the sandbox details:
                  eSewa ID <b>9806800001</b>, password <b>Nepal@123</b>, MPIN <b>1122</b>, token <b>123456</b>.
                </p>
                <p className="mt-1">
                  The form is signed with HMAC-SHA256 and verified on the way back, following eSewa's official ePay v2 documentation.
                </p>
              </div>
            ) : (
              <p className="rounded-lg bg-amber-50 p-3 text-xs text-amber-800">
                Fake bank details: MICRO TEST BANK - account 0000-1111-2222. No real transfer happens.
              </p>
            )}

            <ErrorNote message={error} />
            <InfoNote message={message} />

            <button className="btn btn-primary w-full" disabled={busy}>
              {busy
                ? 'Please wait...'
                : method === 'ESewa'
                  ? `Pay ${money(Number(amount) || 0, currency.symbol)} with eSewa`
                  : `Transfer ${money(Number(amount) || 0, currency.symbol)} (mock)`}
            </button>
          </form>
        </Card>

        <Card title="Recent deposits" icon={ReceiptText}>
          {(wallet.data?.deposits ?? []).length === 0 ? <Empty text="No deposits yet." /> : (
            <table className="w-full">
              <thead>
                <tr>
                  <th className="th">Amount</th><th className="th">Method</th><th className="th">Status</th>
                  <th className="th">Receipt</th><th className="th">When</th>
                </tr>
              </thead>
              <tbody>
                {(wallet.data?.deposits ?? []).map((d) => (
                  <tr key={d.id}>
                    <td className="td text-right font-medium">{num(d.amount)}</td>
                    <td className="td">{d.method === 'ESewa' ? 'eSewa' : 'Bank transfer'}</td>
                    <td className="td"><Badge text={d.status} /></td>
                    <td className="td text-xs text-gray-500">{d.referenceId}</td>
                    <td className="td text-gray-500">{when(d.madeAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>
      </div>

      <Card title="Transaction ledger" icon={ScrollText}>
        {(ledger.data ?? []).length === 0 ? <Empty text="No transactions yet." /> : (
          <table className="w-full">
            <thead>
              <tr>
                <th className="th">Type</th><th className="th">Description</th><th className="th text-right">Amount</th>
                <th className="th text-right">Balance after</th><th className="th">Reference</th><th className="th">When</th>
              </tr>
            </thead>
            <tbody>
              {(ledger.data ?? []).map((entry) => (
                <tr key={entry.id}>
                  <td className="td"><Badge text={entry.type} /></td>
                  <td className="td text-gray-600">{entry.description}</td>
                  <td className={`td text-right ${entry.amount >= 0 ? 'up' : 'down'}`}>
                    {entry.amount > 0 ? '+' : ''}{num(entry.amount)}
                  </td>
                  <td className="td text-right">{num(entry.balanceAfter)}</td>
                  <td className="td text-xs text-gray-500">{entry.referenceId}</td>
                  <td className="td text-gray-500">{when(entry.happenedAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
    </>
  )
}
