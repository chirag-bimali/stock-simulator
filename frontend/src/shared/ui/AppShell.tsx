import { useState } from 'react'
import { Link, Outlet, useNavigate, useRouterState } from '@tanstack/react-router'
import { Landmark, Menu, type LucideIcon } from 'lucide-react'
import { useApp } from '../lib/appContext'
import { money } from '../lib/format'
import { AccessibleDialog } from './AccessibleDialog'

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
  const currentPath = useRouterState({ select: state => state.location.pathname })
  const [menuOpen, setMenuOpen] = useState(false)
  const [profileOpen, setProfileOpen] = useState(false)
  const [confirmingSignOut, setConfirmingSignOut] = useState(false)
  const currentLink = links.find(link => link.exact
    ? currentPath === link.to
    : currentPath === link.to || currentPath.startsWith(`${link.to}/`)) ?? links[0]
  const initials = user?.fullName.trim().split(/\s+/).slice(0, 2).map(part => part[0]).join('') ?? ''

  function openProfile() {
    setConfirmingSignOut(false)
    setProfileOpen(true)
  }

  function closeProfile() {
    setProfileOpen(false)
    setConfirmingSignOut(false)
  }

  function confirmSignOut() {
    closeProfile()
    logout()
    navigate({ to: '/login' })
  }

  return (
    <div className="workspace">
      <header className="workspace-header">
        <Link to={links[0].to} className="workspace-brand" aria-label={`${subtitle} home`}>
          <span className="workspace-logo"><Landmark size={20} aria-hidden="true" /></span>
          <span className="workspace-brand-copy">
            <b>Stock Playground</b>
            <small>{subtitle}</small>
          </span>
        </Link>

        <button
          type="button"
          className="workspace-menu-trigger"
          aria-expanded={menuOpen}
          aria-controls="workspace-navigation"
          aria-label={`Open ${user?.role ?? 'workspace'} navigation`}
          onClick={() => setMenuOpen(open => !open)}
        >
          <Menu size={18} aria-hidden="true" />
          <span>{currentLink.label}</span>
        </button>

        <nav id="workspace-navigation" className={`workspace-nav ${menuOpen ? 'is-open' : ''}`} aria-label={`${user?.role ?? 'Workspace'} pages`}>
          {links.map(link => {
            const active = link.exact
              ? currentPath === link.to
              : currentPath === link.to || currentPath.startsWith(`${link.to}/`)
            const Icon = link.icon
            return (
              <Link
                key={link.to}
                to={link.to}
                aria-current={active ? 'page' : undefined}
                onClick={() => setMenuOpen(false)}
              >
                <Icon size={16} aria-hidden="true" />
                {link.label}
              </Link>
            )
          })}
        </nav>

        <div className="workspace-account">
          {showWallet && (
            <div className="workspace-balance" aria-label="Available virtual cash">
              <small>Virtual cash</small>
              <b>{money(user?.walletBalance ?? 0, currency.symbol)}</b>
            </div>
          )}
          <button
            type="button"
            className="workspace-profile"
            aria-haspopup="dialog"
            aria-expanded={profileOpen}
            aria-label={`Open profile for ${user?.fullName ?? 'account'}`}
            onClick={openProfile}
          >
            <span className="workspace-avatar" aria-hidden="true">{initials}</span>
            <span className="workspace-profile-copy"><b>{user?.fullName}</b><small>{user?.role}</small></span>
          </button>
        </div>
      </header>

      <main className="app-main space-y-4 sm:space-y-6">
        <Outlet />
      </main>

      {profileOpen && (
        <AccessibleDialog
          title={confirmingSignOut ? 'Confirm sign out' : 'Profile'}
          close={closeProfile}
          focusKey={confirmingSignOut ? 'confirm-sign-out' : 'profile'}
        >
          {confirmingSignOut ? (
            <>
              <p>Sign out of the Stock Playground workspace?</p>
              <div className="task-dialog-actions">
                <button type="button" className="btn btn-ghost" data-dialog-focus onClick={() => setConfirmingSignOut(false)}>Stay signed in</button>
                <button type="button" className="btn btn-danger" onClick={confirmSignOut}>Confirm sign out</button>
              </div>
            </>
          ) : (
            <>
              <p className="task-profile-name">{user?.fullName}</p>
              <p className="task-profile-meta">{user?.email} · {user?.role}</p>
              <button type="button" className="btn btn-ghost task-sign-out" data-dialog-focus onClick={() => setConfirmingSignOut(true)}>Sign out</button>
            </>
          )}
        </AccessibleDialog>
      )}
    </div>
  )
}
