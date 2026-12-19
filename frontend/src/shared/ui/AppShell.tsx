import { useState } from 'react'
import { Link, Outlet, useNavigate, useRouterState } from '@tanstack/react-router'
import { Landmark, LogOut, Menu, Wallet, X, type LucideIcon } from 'lucide-react'
import { useApp } from '../lib/appContext'
import { money } from '../lib/format'

// The frame shared by the three role dashboards: a sidebar with icons on desktop,
// a slide-in menu on phones, and a top bar with the signed-in user and sign out.

export interface ShellLink {
  to: string
  label: string
  icon: LucideIcon
  exact?: boolean
}

interface AppShellProps {
  subtitle: string
  links: ShellLink[]
  /** Show the cash balance in the top bar (investor only). */
  showWallet?: boolean
}

export function AppShell({ subtitle, links, showWallet = false }: AppShellProps) {
  const { user, currency, logout } = useApp()
  const navigate = useNavigate()
  const currentPath = useRouterState({ select: (state) => state.location.pathname })
  const [menuOpen, setMenuOpen] = useState(false)

  function signOut() {
    logout()
    navigate({ to: '/login' })
  }

  const sidebarBody = (
    <>
      <div className="flex items-center gap-2.5 border-b border-gray-100 px-4 py-4">
        <span className="flex h-9 w-9 items-center justify-center rounded-lg bg-indigo-600 text-white">
          <Landmark size={18} />
        </span>
        <div className="min-w-0">
          <p className="text-sm font-semibold text-gray-900">Stock Playground</p>
          <p className="text-xs text-gray-500">{subtitle}</p>
        </div>
      </div>
      <nav className="space-y-1 p-2">
        {links.map((link) => {
          const active = link.exact ? currentPath === link.to : currentPath.startsWith(link.to)
          const Icon = link.icon
          return (
            <Link
              key={link.to}
              to={link.to}
              onClick={() => setMenuOpen(false)}
              className={`flex items-center gap-3 rounded-lg px-3 py-2.5 text-sm transition-colors ${
                active
                  ? 'bg-indigo-50 font-semibold text-indigo-700'
                  : 'text-gray-600 hover:bg-gray-50 hover:text-gray-900'
              }`}
            >
              <Icon size={18} strokeWidth={active ? 2.2 : 1.8} />
              {link.label}
            </Link>
          )
        })}
      </nav>
    </>
  )

  return (
    <div className="min-h-screen lg:flex">
      {/* Desktop sidebar */}
      <aside className="hidden w-60 shrink-0 border-r border-gray-200 bg-white lg:block">
        <div className="sticky top-0">{sidebarBody}</div>
      </aside>

      {/* Phone: slide-in menu */}
      {menuOpen && (
        <div className="fixed inset-0 z-40 lg:hidden">
          <div className="absolute inset-0 bg-black/40" onClick={() => setMenuOpen(false)} />
          <aside className="absolute left-0 top-0 h-full w-64 overflow-y-auto bg-white shadow-xl">
            <div className="flex justify-end px-2 pt-2">
              <button
                aria-label="Close menu"
                className="rounded-lg p-2 text-gray-500 hover:bg-gray-100"
                onClick={() => setMenuOpen(false)}
              >
                <X size={18} />
              </button>
            </div>
            {sidebarBody}
          </aside>
        </div>
      )}

      <div className="min-w-0 flex-1">
        <header className="sticky top-0 z-30 flex items-center justify-between gap-3 border-b border-gray-200 bg-white px-4 py-3 sm:px-6">
          <div className="flex min-w-0 items-center gap-3">
            <button
              aria-label="Open menu"
              className="rounded-lg p-2 text-gray-600 hover:bg-gray-100 lg:hidden"
              onClick={() => setMenuOpen(true)}
            >
              <Menu size={20} />
            </button>
            <div className="min-w-0">
              <p className="truncate text-sm font-medium text-gray-900">{user?.fullName}</p>
              <p className="text-xs text-gray-500">{user?.role}</p>
            </div>
          </div>

          <div className="flex shrink-0 items-center gap-2 sm:gap-4">
            {showWallet && (
              <div className="flex items-center gap-2 rounded-lg bg-gray-50 px-2.5 py-1.5 sm:px-3">
                <Wallet size={16} className="text-indigo-600" />
                <div className="text-right leading-tight">
                  <p className="hidden text-[10px] uppercase tracking-wide text-gray-500 sm:block">Cash</p>
                  <p className="text-xs font-semibold text-gray-900 sm:text-sm">
                    {money(user?.walletBalance ?? 0, currency.symbol)}
                  </p>
                </div>
              </div>
            )}
            <button className="btn btn-ghost !px-2.5 sm:!px-3.5" onClick={signOut} aria-label="Sign out">
              <LogOut size={16} />
              <span className="hidden sm:inline">Sign out</span>
            </button>
          </div>
        </header>

        <main className="space-y-4 p-4 sm:space-y-6 sm:p-6">
          <Outlet />
        </main>
      </div>
    </div>
  )
}
