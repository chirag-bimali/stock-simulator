import { useState, type FormEvent } from 'react'
import { Users as UsersIcon } from 'lucide-react'
import { api } from '../../shared/api/client'
import type { User } from '../../shared/api/types'
import { useApp } from '../../shared/lib/appContext'
import { useLiveData } from '../../shared/lib/useLiveData'
import { money, when } from '../../shared/lib/format'
import { Badge, Card, Empty, ErrorNote, InfoNote, Loading } from '../../shared/ui/parts'

// Admin: every user, and the ability to change a user's role.

function AutomationControl({ user, reload }: { user: User; reload: () => Promise<void> }) {
  const [busy, setBusy] = useState(false)
  const [note, setNote] = useState('')
  if (user.role !== 'Investor' || user.isBot) return null

  async function mark() {
    if (!window.confirm(`Permanently mark ${user.email} as automated? This removes the account from human rankings and disables self-funding.`)) return
    setBusy(true)
    try {
      await api.post(`/admin/users/${user.id}/automated`, {})
      await reload()
    } catch (error) {
      setNote(error instanceof Error ? error.message : 'Could not mark account.')
    } finally { setBusy(false) }
  }

  async function grant(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const amount = Number(new FormData(form).get('amount'))
    const key = `stock-playground:pending-grant:${user.id}`
    setBusy(true)
    try {
      // Keep the same request ID on a retry, including after a page refresh.
      const previous = JSON.parse(sessionStorage.getItem(key) ?? 'null')
      const request = previous?.amount === amount ? previous : { amount, requestId: crypto.randomUUID() }
      sessionStorage.setItem(key, JSON.stringify(request))
      await api.post(`/admin/users/${user.id}/grants`, request)
      sessionStorage.removeItem(key)
      form.reset()
      setNote('Grant recorded.')
      await reload()
    } catch (error) {
      setNote(error instanceof Error ? error.message : 'Grant not confirmed. Retry with the same amount.')
    } finally { setBusy(false) }
  }

  return <>
    {user.isAutomated ? <form onSubmit={grant} className="flex items-center gap-2">
      <input className="input w-28" name="amount" aria-label={`Grant amount for ${user.email}`} type="number" step="0.01" min="0.01" required />
      <button className="btn btn-primary" disabled={busy}>Grant funds</button>
    </form> : <button className="btn" disabled={busy} onClick={mark}>Mark automated</button>}
    {note && <p role="status">{note}</p>}
  </>
}

export default function AdminUsersPage() {
  const { currency } = useApp()
  const users = useLiveData<User[]>('/admin/users', 8000)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [creating, setCreating] = useState(false)

  async function createOfficer(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const fields = new FormData(form)
    setCreating(true)
    setError('')
    setMessage('')
    try {
      const officer = await api.post<User>('/admin/officers', Object.fromEntries(fields))
      form.reset()
      setMessage(`${officer.fullName} can now sign in as an exchange officer.`)
      await users.reload()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not create officer.')
    } finally {
      setCreating(false)
    }
  }

  async function changeRole(userId: number, role: string) {
    setError('')
    setMessage('')
    try {
      const result = await api.post<User>(`/admin/users/${userId}/role`, { role })
      setMessage(`${result.fullName} is now ${result.role}.`)
      await users.reload()
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not change role.')
    }
  }

  if (users.loading || users.data === null) return <Loading />

  return (
    <>
      <ErrorNote message={error} />
      <InfoNote message={message} />
      <Card title="Create exchange officer" icon={UsersIcon}>
        <form onSubmit={createOfficer} className="space-y-4">
          <div className="grid gap-3 sm:grid-cols-3">
            <label className="label">Full name<input className="input" name="fullName" required /></label>
            <label className="label">Email<input className="input" type="email" name="email" required /></label>
            <label className="label">Password<input className="input" type="password" autoComplete="new-password" name="password" minLength={6} required /></label>
          </div>
          <button className="btn btn-primary" disabled={creating}>{creating ? 'Creating…' : 'Create officer'}</button>
        </form>
      </Card>
      <Card title="All users" icon={UsersIcon}>
        {(users.data ?? []).length === 0 ? <Empty text="No users." /> : (
          <table className="w-full">
            <thead>
              <tr>
                <th className="th">Name</th><th className="th">Email</th><th className="th text-right">Wallet</th>
                <th className="th">Role</th><th className="th">Joined</th><th className="th">Change role</th>
                <th className="th">Automation</th>
              </tr>
            </thead>
            <tbody>
              {(users.data ?? []).map((user) => (
                <tr key={user.id}>
                  <td className="td font-medium">
                    {user.fullName}
                    {user.isBot && <span className="ml-2 rounded bg-gray-100 px-1.5 py-0.5 text-xs text-gray-500">bot</span>}
                    {user.isAutomated && <span className="ml-2 text-xs text-gray-500">automated investor</span>}
                  </td>
                  <td className="td text-gray-600">{user.email}</td>
                  <td className="td text-right">{money(user.walletBalance, currency.symbol)}</td>
                  <td className="td"><Badge text={user.role} /></td>
                  <td className="td text-gray-500">{when(user.joinedAt)}</td>
                  <td className="td">
                    <select
                      className="input w-32"
                      value={user.role}
                      disabled={user.role === 'Admin' || user.isAutomated}
                      onChange={(e) => changeRole(user.id, e.target.value)}
                    >
                      <option value="Investor">Investor</option>
                      <option value="Officer">Officer</option>
                      <option value="Admin">Admin</option>
                    </select>
                  </td>
                  <td className="td"><AutomationControl user={user} reload={users.reload} /></td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
    </>
  )
}
