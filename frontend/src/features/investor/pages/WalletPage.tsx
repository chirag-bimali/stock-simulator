import { useEffect, useMemo, useState } from 'react'
import {
  Landmark, ReceiptText, ScrollText, Smartphone, Wallet as WalletIcon,
} from 'lucide-react'
import { api } from '../../../shared/api/client'
import type {
  Deposit, LedgerEntry, PaymentAttempt, PaymentCheckResult, PaymentProviders, SandboxPaymentForm,
  SandboxPaymentRedirect, Wallet,
} from '../../../shared/api/types'
import { useApp } from '../../../shared/lib/appContext'
import { useLiveData } from '../../../shared/lib/useLiveData'
import { money, num, when } from '../../../shared/lib/format'
import { Badge, Card, Empty, Loading } from '../../../shared/ui/parts'
import { walletHistoryView } from './walletHistoryView'

type PaymentMethodChoice = 'ESewa' | 'Khalti' | 'BankTransfer'
type HistoryRow = {
  key: string
  amount: number
  method: string
  status: string
  reference: string
  madeAt: string
  attemptId?: number
  statusChecksRemaining?: number
}

const esewaDocs = 'https://developer.esewa.com.np/pages/Epay'
const esewaSignup = 'https://merchant.esewa.com.np/auth/register-merchant'
const khaltiSignup = 'https://develop-admin.khalti.com/#/join/merchant'

function methodLabel(method: string) {
  switch (method) {
    case 'ESewa': return 'eSewa'
    case 'ESewaSandbox': return 'eSewa sandbox'
    case 'Khalti': return 'Khalti sandbox'
    case 'BankTransfer': return 'Mock bank transfer'
    case 'AdminGrant': return 'Admin grant'
    default: return 'Unknown method'
  }
}

function providerLabel(provider: string) {
  return provider === 'ESewa' ? 'eSewa sandbox' : provider === 'Khalti' ? 'Khalti sandbox' : 'Unknown provider'
}

export default function WalletPage() {
  const { user, currency, refreshUser } = useApp()
  const wallet = useLiveData<Wallet>('/investor/wallet', 8000)
  const ledger = useLiveData<LedgerEntry[]>('/investor/ledger', 8000)
  const paymentProviders = useLiveData<PaymentProviders>('/investor/wallet/payment-providers', 0)
  const paymentAttempts = useLiveData<PaymentAttempt[]>('/investor/wallet/payment-attempts', 8000)
  const [method, setMethod] = useState<PaymentMethodChoice>('ESewa')
  const [amount, setAmount] = useState('5000')
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [busy, setBusy] = useState(false)
  const [busyLabel, setBusyLabel] = useState('')
  const [checking, setChecking] = useState<Record<number, boolean>>({})
  const [attemptErrors, setAttemptErrors] = useState<Record<number, string>>({})

  const options = paymentProviders.data?.providers ?? []
  const selectedProvider = method === 'BankTransfer'
    ? undefined
    : options.find(option => option.provider === method)
  const providerConfigured = method === 'BankTransfer' || selectedProvider?.enabled === true

  const history = useMemo<HistoryRow[]>(() => {
    const deposits: HistoryRow[] = (wallet.data?.deposits ?? []).map((deposit: Deposit) => ({
      key: `deposit-${deposit.id}`,
      amount: deposit.amount,
      method: methodLabel(deposit.method),
      status: deposit.status,
      reference: deposit.referenceId,
      madeAt: deposit.madeAt,
    }))
    const attempts: HistoryRow[] = (paymentAttempts.data ?? []).map(attempt => ({
      key: `attempt-${attempt.id}`,
      amount: attempt.amount,
      method: providerLabel(attempt.provider),
      status: attempt.status,
      reference: attempt.status === 'Pending' ? 'Awaiting provider confirmation' : 'No provider receipt',
      madeAt: attempt.createdAt,
      attemptId: attempt.id,
      statusChecksRemaining: attempt.statusChecksRemaining,
    }))
    return [...attempts, ...deposits].sort((a, b) => Date.parse(b.madeAt) - Date.parse(a.madeAt))
  }, [wallet.data?.deposits, paymentAttempts.data])
  const historyView = walletHistoryView(
    history.length > 0,
    paymentAttempts.data !== null,
    paymentAttempts.loading,
    paymentAttempts.error,
  )
  const historyUnavailable = historyView === 'attempts-unavailable' || historyView === 'rows-unavailable'
  const historyHasRows = historyView === 'rows' || historyView === 'rows-unavailable'

  // Provider callbacks carry only an attempt ID; display and act on status saved by the backend.
  useEffect(() => {
    const params = new URLSearchParams(window.location.search)
    if (!params.has('payment')) return
    const attemptId = Number(params.get('attemptId'))
    window.history.replaceState({}, '', '/investor/wallet')
    if (!Number.isInteger(attemptId) || attemptId <= 0) {
      queueMicrotask(() => setMessage('The provider return could not be matched to a saved payment attempt. No money was added.'))
      return
    }

    let cancelled = false
    api.get<PaymentAttempt>(`/investor/wallet/payment-attempts/${attemptId}`)
      .then(async attempt => {
        if (cancelled) return
        if (attempt.status === 'Completed') {
          setMessage(`Payment confirmed. ${money(attempt.amount, currency.symbol)} in virtual funds was added.`)
          await refreshUser()
          await wallet.reload()
          await ledger.reload()
        } else if (attempt.status === 'Failed') {
          setMessage('The provider confirmed this payment did not complete. No money was added.')
        } else {
          setMessage('Payment is still pending. No money has been added; use Check status on the saved attempt below.')
        }
        await paymentAttempts.reload()
      })
      .catch(problem => {
        if (!cancelled) setError(problem instanceof Error ? problem.message : 'Could not load the saved payment status.')
      })
    return () => { cancelled = true }
    // The callback URL is consumed only once; useLiveData reload functions are stable for this screen.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  async function submit(event: React.FormEvent) {
    event.preventDefault()
    setError('')
    setMessage('')
    if (method === 'BankTransfer') {
      setBusy(true)
      setBusyLabel('Adding mock bank transfer…')
      try {
        const result = await api.post<Deposit>('/investor/wallet/deposit', {
          amount: Number(amount),
          method: 'BankTransfer',
        })
        setMessage(`Added ${money(result.amount, currency.symbol)} by mock bank transfer. Receipt: ${result.referenceId}`)
        await refreshUser()
        await wallet.reload()
        await ledger.reload()
      } catch (problem) {
        setError(problem instanceof Error ? problem.message : 'Mock bank transfer failed.')
      } finally {
        setBusy(false)
        setBusyLabel('')
      }
      return
    }

    if (!selectedProvider?.enabled) {
      setError(selectedProvider?.message ?? `${method === 'ESewa' ? 'eSewa' : 'Khalti'} sandbox availability is not loaded yet.`)
      return
    }

    const providerName = method === 'ESewa' ? 'eSewa' : 'Khalti'
    setBusy(true)
    setBusyLabel(`Opening ${providerName} sandbox…`)
    try {
      if (method === 'ESewa') {
        const payment = await api.post<SandboxPaymentForm>('/investor/wallet/esewa/initiate', { amount: Number(amount) })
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
      } else {
        const payment = await api.post<SandboxPaymentRedirect>('/investor/wallet/khalti/initiate', { amount: Number(amount) })
        window.location.assign(payment.paymentUrl)
      }
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : `Could not open the ${providerName} sandbox.`)
      setBusy(false)
      setBusyLabel('')
    }
  }

  async function checkStatus(attemptId: number) {
    setChecking(current => ({ ...current, [attemptId]: true }))
    setAttemptErrors(current => ({ ...current, [attemptId]: '' }))
    try {
      const result = await api.post<PaymentCheckResult>(`/investor/wallet/payment-attempts/${attemptId}/check`)
      setMessage(result.message)
      await paymentAttempts.reload()
      if (result.status === 'Completed') {
        await refreshUser()
        await wallet.reload()
        await ledger.reload()
      }
    } catch (problem) {
      setAttemptErrors(current => ({
        ...current,
        [attemptId]: problem instanceof Error ? problem.message : 'Could not check this payment status.',
      }))
    } finally {
      setChecking(current => ({ ...current, [attemptId]: false }))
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
            <p className="text-2xl font-semibold">{money(wallet.data.balance, currency.symbol)}</p>
          </div>
        </div>
        <p className="text-xs font-medium text-gray-600 sm:max-w-xs sm:text-right">
          Virtual money only. No real money is charged or transferred.
        </p>
      </div>

      <div className="grid grid-cols-1 gap-4 sm:gap-6 xl:grid-cols-2">
        {user?.isAutomated ? <Card title="Account funding" icon={WalletIcon}>
          An admin grants virtual funds to this automated investor.
        </Card> : <Card title="Add virtual money" icon={WalletIcon}>
          <div className="mb-4 grid grid-cols-2 gap-3 sm:grid-cols-3" role="group" aria-label="Payment method">
            <button
              type="button"
              aria-pressed={method === 'ESewa'}
              onClick={() => setMethod('ESewa')}
              className={`btn ${method === 'ESewa' ? 'btn-primary' : 'btn-ghost'} focus-visible:outline focus-visible:outline-2 focus-visible:outline-indigo-600 focus-visible:outline-offset-2`}
            >
              <Smartphone size={16} /> eSewa sandbox
            </button>
            <button
              type="button"
              aria-pressed={method === 'Khalti'}
              onClick={() => setMethod('Khalti')}
              className={`btn ${method === 'Khalti' ? 'btn-primary' : 'btn-ghost'} focus-visible:outline focus-visible:outline-2 focus-visible:outline-indigo-600 focus-visible:outline-offset-2`}
            >
              <Smartphone size={16} /> Khalti sandbox
            </button>
            <button
              type="button"
              aria-pressed={method === 'BankTransfer'}
              onClick={() => setMethod('BankTransfer')}
              className={`btn col-span-2 sm:col-span-1 ${method === 'BankTransfer' ? 'btn-primary' : 'btn-ghost'} focus-visible:outline focus-visible:outline-2 focus-visible:outline-indigo-600 focus-visible:outline-offset-2`}
            >
              <Landmark size={16} /> Mock bank transfer
            </button>
          </div>

          <form onSubmit={submit} className="space-y-3">
            <div>
              <label className="label" htmlFor="wallet-deposit-amount">Amount ({currency.code})</label>
              <input
                id="wallet-deposit-amount"
                className="input"
                type="number"
                min={1}
                step="0.01"
                value={amount}
                onChange={(event) => setAmount(event.target.value)}
                required
              />
            </div>

            {method === 'ESewa' && (
              <div className="wallet-sandbox-warning rounded-lg bg-emerald-50 p-3 text-xs leading-relaxed text-emerald-900">
                <p className="font-semibold">Official eSewa ePay sandbox</p>
                <p className="mt-1">{paymentProviders.loading ? 'Checking sandbox availability…' : selectedProvider?.message}</p>
                <details className="wallet-setup-help">
                  <summary>Sandbox login &amp; setup help</summary>
                  <div className="wallet-setup-details">
                    <p>Test IDs: 9711111111, 9711111112, or 9711111113. Password: <b>Test@123</b>; MPIN: <b>1122</b>; token: <b>123456</b>.</p>
                    <a href={esewaDocs} target="_blank" rel="noreferrer">Official eSewa sandbox documentation</a>
                    <a href={esewaSignup} target="_blank" rel="noreferrer">eSewa merchant registration</a>
                  </div>
                </details>
              </div>
            )}
            {method === 'Khalti' && (
              <div className="wallet-sandbox-warning rounded-lg bg-violet-50 p-3 text-xs leading-relaxed text-violet-900">
                <p className="font-semibold">Official Khalti sandbox</p>
                <p className="mt-1">{paymentProviders.loading ? 'Checking sandbox availability…' : selectedProvider?.message}</p>
                <details className="wallet-setup-help">
                  <summary>Sandbox login &amp; setup help</summary>
                  <div className="wallet-setup-details">
                    <p>Test IDs: 9800000000–9800000005. MPIN: <b>1111</b>; OTP: <b>987654</b>.</p>
                    <a href={khaltiSignup} target="_blank" rel="noreferrer">Khalti sandbox merchant signup</a>
                  </div>
                </details>
              </div>
            )}
            {method === 'BankTransfer' && (
              <p className="rounded-lg bg-amber-50 p-3 text-xs text-amber-800">
                Mock bank transfer adds virtual money immediately. No bank account or real transfer is needed.
              </p>
            )}

            {paymentProviders.error && method !== 'BankTransfer' && (
              <p role="alert" className="rounded-lg bg-red-50 px-3 py-2 text-sm text-red-700">
                Could not load sandbox availability. Mock bank transfer remains available.
              </p>
            )}
            {error && <p role="alert" className="rounded-lg bg-red-50 px-3 py-2 text-sm text-red-700">{error}</p>}
            {message && <p role="status" className="rounded-lg bg-emerald-50 px-3 py-2 text-sm text-emerald-800">{message}</p>}

            <button
              type="submit"
              className="btn btn-primary w-full focus-visible:outline focus-visible:outline-2 focus-visible:outline-indigo-600 focus-visible:outline-offset-2"
              disabled={busy || (method !== 'BankTransfer' && (paymentProviders.loading || !providerConfigured))}
            >
              {busy
                ? busyLabel
                : method === 'ESewa'
                  ? `Open ${money(Number(amount) || 0, currency.symbol)} eSewa sandbox`
                  : method === 'Khalti'
                    ? `Open ${money(Number(amount) || 0, currency.symbol)} Khalti sandbox`
                    : `Add ${money(Number(amount) || 0, currency.symbol)} by mock bank transfer`}
            </button>
          </form>
        </Card>}

        <Card title="Recent deposits and payment attempts" icon={ReceiptText}>
          {historyUnavailable && (
            <div role="alert" className="mb-3 rounded-lg bg-red-50 px-3 py-2 text-sm text-red-700">
              <p>Payment attempts couldn’t be loaded.</p>
              <button
                type="button"
                className="mt-1 font-semibold underline focus-visible:outline focus-visible:outline-2 focus-visible:outline-indigo-600 focus-visible:outline-offset-2"
                onClick={() => paymentAttempts.reload()}
              >
                Retry history
              </button>
            </div>
          )}
          {historyView === 'loading' && <p className="text-sm text-gray-500">Loading payment attempts…</p>}
          {historyView === 'empty' && <Empty text="No deposits or payment attempts yet." />}
          {historyHasRows && (
            <table className="w-full">
              <thead>
                <tr>
                  <th className="th">Amount</th><th className="th">Method</th><th className="th">Status</th>
                  <th className="th">Receipt</th><th className="th">When</th>
                </tr>
              </thead>
              <tbody>
                {history.map(row => (
                  <tr key={row.key}>
                    <td className="td text-right font-medium">{num(row.amount)}</td>
                    <td className="td">{row.method}</td>
                    <td className="td">
                      <div className="flex flex-col items-start gap-1">
                        <Badge text={row.status} />
                        {row.attemptId && row.status === 'Pending' && (
                          <button
                            type="button"
                            className="text-xs font-semibold text-indigo-700 underline focus-visible:outline focus-visible:outline-2 focus-visible:outline-indigo-600 focus-visible:outline-offset-2"
                            onClick={() => checkStatus(row.attemptId!)}
                            disabled={checking[row.attemptId] || row.statusChecksRemaining === 0}
                          >
                            {checking[row.attemptId]
                              ? 'Checking…'
                              : row.statusChecksRemaining === 0 ? 'Check limit reached' : 'Check status'}
                          </button>
                        )}
                        {row.attemptId && attemptErrors[row.attemptId] && (
                          <span role="alert" className="max-w-40 text-xs text-red-700">{attemptErrors[row.attemptId]}</span>
                        )}
                      </div>
                    </td>
                    <td className="td text-xs text-gray-500">{row.reference}</td>
                    <td className="td text-gray-500">{when(row.madeAt)}</td>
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
