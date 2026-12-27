import { useState } from 'react'
import { useNavigate } from '@tanstack/react-router'
import { Landmark, LogIn } from 'lucide-react'
import { api } from '../../shared/api/client'
import type { LoginResult } from '../../shared/api/types'
import { useApp } from '../../shared/lib/appContext'
import { ErrorNote } from '../../shared/ui/parts'

// First screen: sign in with an existing account or create a new one.

export default function LoginPage() {
  const { login } = useApp()
  const navigate = useNavigate()
  const [mode, setMode] = useState<'login' | 'register'>('login')
  const [fullName, setFullName] = useState('')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [role, setRole] = useState('Investor')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function submit(event: React.FormEvent) {
    event.preventDefault()
    setError('')
    setBusy(true)
    try {
      const result = mode === 'login'
        ? await api.post<LoginResult>('/auth/login', { email, password })
        : await api.post<LoginResult>('/auth/register', { fullName, email, password, role })
      login(result)
      navigate({ to: '/' })
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Something went wrong.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="min-h-screen flex items-center justify-center px-4">
      <div className="w-full max-w-sm">
        <span className="mb-4 flex h-11 w-11 items-center justify-center rounded-xl bg-indigo-600 text-white">
          <Landmark size={22} />
        </span>
        <h1 className="text-2xl font-semibold text-gray-900">Stock Playground</h1>
        <p className="mt-1 text-sm text-gray-500">A pretend stock exchange. No real money, only virtual cash.</p>

        <form onSubmit={submit} className="card mt-6 space-y-4 p-5">
          {mode === 'register' && (
            <div>
              <label className="label">Full name</label>
              <input className="input" value={fullName} onChange={(e) => setFullName(e.target.value)} required />
            </div>
          )}
          <div>
            <label className="label">Email</label>
            <input className="input" type="email" value={email} onChange={(e) => setEmail(e.target.value)} required />
          </div>
          <div>
            <label className="label">Password</label>
            <input className="input" type="password" value={password} onChange={(e) => setPassword(e.target.value)} required />
          </div>
          {mode === 'register' && (
            <div>
              <label className="label">I am signing up as</label>
              <select className="input" value={role} onChange={(e) => setRole(e.target.value)}>
                <option value="Investor">Investor</option>
                <option value="Officer">Exchange officer</option>
                <option value="Company">Company representative</option>
              </select>
            </div>
          )}

          <ErrorNote message={error} />

          <button className="btn btn-primary w-full" disabled={busy}>
            <LogIn size={16} />
            {busy ? 'Please wait...' : mode === 'login' ? 'Sign in' : 'Create account'}
          </button>
        </form>

        <button
          className="mt-4 w-full text-center text-sm text-indigo-600 hover:underline"
          onClick={() => { setMode(mode === 'login' ? 'register' : 'login'); setError('') }}
        >
          {mode === 'login' ? "New here? Create an investor account" : 'Already have an account? Sign in'}
        </button>

        {import.meta.env.DEV && <div className="mt-6 rounded-lg border border-gray-200 bg-white p-3 text-xs text-gray-500">
          <p className="font-semibold text-gray-700">Demo accounts</p>
          <p className="mt-1">Admin: admin@exchange.test / admin123</p>
          <p>Officer: officer@exchange.test / officer123</p>
          <p>Company: company@exchange.test / company123</p>
          <p>Investor: investor@exchange.test / investor123</p>
        </div>}
      </div>
    </div>
  )
}
