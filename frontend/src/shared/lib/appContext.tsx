import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react'
import { api, clearLogin, getToken, saveLogin } from '../api/client'
import type { LoginResult, User } from '../api/types'

// Holds the logged-in user for the whole app. Screens read it with useApp().

const USER_KEY = 'stock_playground_user'

interface AppContextValue {
  user: User | null
  /** Currency code and symbol, for example NPR and Rs. */
  currency: { code: string; symbol: string }
  login: (result: LoginResult) => void
  logout: () => void
  refreshUser: () => Promise<void>
  /** Called after the admin changes the market currency. */
  applyCurrency: (next: { code: string; symbol: string }) => void
}

const AppContext = createContext<AppContextValue | null>(null)

export function AppProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<User | null>(() => {
    const raw = localStorage.getItem(USER_KEY)
    return getToken() && raw ? (JSON.parse(raw) as User) : null
  })
  const [currency, setCurrency] = useState({ code: 'NPR', symbol: 'Rs.' })

  const login = useCallback((result: LoginResult) => {
    saveLogin(result.token, result.user)
    setUser(result.user)
  }, [])

  const logout = useCallback(() => {
    clearLogin()
    setUser(null)
  }, [])

  const refreshUser = useCallback(async () => {
    if (!getToken()) return
    try {
      const fresh = await api.get<User>('/auth/me')
      localStorage.setItem(USER_KEY, JSON.stringify(fresh))
      setUser(fresh)
    } catch {
      logout()
    }
  }, [logout])

  // Load the market currency once; this endpoint is public.
  useEffect(() => {
    fetch('/api/market/settings')
      .then((r) => (r.ok ? r.json() : null))
      .then((data) => data && setCurrency(data))
      .catch(() => undefined)
  }, [])

  const value = useMemo(
    () => ({ user, currency, login, logout, refreshUser, applyCurrency: setCurrency }),
    [user, currency, login, logout, refreshUser],
  )

  return <AppContext.Provider value={value}>{children}</AppContext.Provider>
}

export function useApp() {
  const context = useContext(AppContext)
  if (!context) throw new Error('useApp must be used inside AppProvider')
  return context
}
