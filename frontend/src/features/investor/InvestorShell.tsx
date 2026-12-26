import { useEffect, useLayoutEffect, useRef, useState, type MouseEvent as ReactMouseEvent, type ReactNode } from 'react'
import { Link, Outlet, useNavigate, useRouterState } from '@tanstack/react-router'
import { ChartNoAxesCombined, ChevronDown, Menu } from 'lucide-react'
import type { NewsItem, User } from '../../shared/api/types'
import { useApp } from '../../shared/lib/appContext'
import { money } from '../../shared/lib/format'
import { InvestorAccountContext, type InvestorAccount } from './investorAccount'
import { useMarketFeed } from './market/useMarketFeed'
import { npt } from './market/orders'
import { currentInvestorLink, investorLinks, isInvestorLinkActive } from './navigation'
import './InvestorShell.css'

// One white navigation bar for every investor page, including the Market terminal.
// Smaller widths replace the seven desktop links with a current-page menu button.

function InvestorDialog({ id, title, close, children }: { id: string; title: string; close: () => void; children: ReactNode }) {
  const ref = useRef<HTMLDialogElement>(null)
  useLayoutEffect(() => {
    const dialog = ref.current!
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null
    dialog.showModal()
    return () => { dialog.close(); if (opener?.isConnected) opener.focus() }
  }, [])
  useLayoutEffect(() => {
    const dialog = ref.current
    const first = dialog?.querySelector<HTMLElement>('[data-inv-focus]') ?? dialog?.querySelector('button')
    first?.focus()
  }, [title])
  return (
    <dialog
      ref={ref}
      id={id}
      className="inv-dialog"
      aria-labelledby={`${id}-title`}
      onCancel={(event) => { event.preventDefault(); close() }}
      onClick={(event) => { if (event.target === event.currentTarget) close() }}
    >
      <header className="inv-dialog-head">
        <h2 id={`${id}-title`}>{title}</h2>
        <button type="button" aria-label={`Close ${title}`} onClick={close}>×</button>
      </header>
      <div className="inv-dialog-body">{children}</div>
    </dialog>
  )
}

// Dashboard owns only /investor; every other link also owns its nested routes.
const navActiveOptions = (exact = false) => ({ exact, includeSearch: false })

function MarketNews() {
  const news = useMarketFeed<NewsItem[]>('/market/news')
  return (
    <div className="inv-news-list">
      {news.error && <p role="alert">Market news unavailable. {news.error}</p>}
      {!news.error && !news.data && <p>Loading news…</p>}
      {news.data?.length === 0 && <p>No market news yet.</p>}
      {news.data?.map((item, index) => (
        <p key={`${item.createdAt}-${index}`}>{item.headline}<small>{npt(item.createdAt)} NPT</small></p>
      ))}
    </div>
  )
}

export default function InvestorShell() {
  const { user, currency, logout } = useApp()
  const navigate = useNavigate()
  const pathname = useRouterState({ select: (state) => state.location.pathname })
  const account = useMarketFeed<User>('/auth/me')
  const [dialog, setDialog] = useState('')
  const [confirmingSignOut, setConfirmingSignOut] = useState(false)
  const knownBalance = useRef<number | null>(null)
  const refreshAccount = useRef(account.refresh)
  useEffect(() => { refreshAccount.current = account.refresh })

  // Pages call refreshUser after wallet changes; pull the shared balance feed right away.
  const walletBalance = user?.walletBalance
  useEffect(() => {
    if (walletBalance == null) return
    if (knownBalance.current !== null && knownBalance.current !== walletBalance) refreshAccount.current()
    knownBalance.current = walletBalance
  }, [walletBalance])

  const current = currentInvestorLink(pathname)
  const balance = account.data?.walletBalance ?? user?.walletBalance ?? null
  const stale = account.stale
  const initials = user?.fullName.trim().split(/\s+/).slice(0, 2).map((part) => part[0]).join('') ?? ''
  const market = pathname === '/investor/market'

  function requestSignOut() {
    setConfirmingSignOut(true)
  }

  function confirmSignOut() {
    setDialog('')
    setConfirmingSignOut(false)
    logout()
    navigate({ to: '/login' })
  }

  function closeAccount() {
    setDialog('')
    setConfirmingSignOut(false)
  }

  // The brand and balance are shortcuts outside the page menus. Plain anchors keep
  // them from receiving a second aria-current on Dashboard or Wallet.
  function followHeaderLink(event: ReactMouseEvent<HTMLAnchorElement>, to: '/investor' | '/investor/wallet') {
    if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return
    event.preventDefault()
    navigate({ to })
  }

  const accountContext: InvestorAccount = account

  return (
    <InvestorAccountContext.Provider value={accountContext}>
      <div className="flex min-h-screen flex-col">
        <header className="inv-header">
          <a href="/investor" className="inv-brand" aria-label="Stock Playground dashboard" onClick={(event) => followHeaderLink(event, '/investor')}>
            <span className="inv-logo"><ChartNoAxesCombined aria-hidden="true" /></span>
            <span className="inv-brand-text">Stock Playground</span>
          </a>
          <button
            type="button"
            className="inv-switcher"
            aria-haspopup="dialog"
            aria-expanded={dialog === 'pages'}
            aria-controls="investor-pages-dialog"
            aria-label={`Switch investor page (current page: ${current.label})`}
            onClick={() => setDialog('pages')}
          >
            <Menu size={18} aria-hidden="true" />
            <b>{current.label}</b>
            <ChevronDown size={14} aria-hidden="true" />
          </button>
          <nav className="inv-links" aria-label="Investor pages">
            {investorLinks.map((link) => (
              <Link key={link.to} to={link.to} activeOptions={navActiveOptions(Boolean(link.exact))}>
                {link.label}
              </Link>
            ))}
          </nav>
          <div className="inv-utilities">
            <a href="/investor/wallet" className="inv-balance mt-wallet" aria-label="Virtual balance and wallet" onClick={(event) => followHeaderLink(event, '/investor/wallet')}>
              <small>Virtual balance{stale && ' · stale'}</small>
              <b>{balance === null ? '—' : money(balance, currency.symbol)}</b>
            </a>
            <button
              type="button"
              className="inv-avatar mt-avatar"
              aria-haspopup="dialog"
              aria-expanded={dialog === 'account'}
              aria-controls="investor-account-dialog"
              aria-label="Investor profile and notifications"
              onClick={() => setDialog('account')}
            >
              {initials}
            </button>
          </div>
        </header>

        <main className={market ? 'app-main app-main-market min-w-0 flex-1' : 'app-main min-w-0 flex-1 space-y-4 sm:space-y-6'}>
          <Outlet />
        </main>
      </div>

      {dialog === 'pages' && (
        <InvestorDialog id="investor-pages-dialog" title="Investor pages" close={() => setDialog('')}>
          <nav className="inv-menu" aria-label="Switch page">
            {investorLinks.map((link) => {
              const active = isInvestorLinkActive(pathname, link)
              return (
                <Link
                  key={link.to}
                  to={link.to}
                  activeOptions={navActiveOptions(Boolean(link.exact))}
                  data-inv-focus={active ? '' : undefined}
                  onClick={() => setDialog('')}
                >
                  {link.label}
                </Link>
              )
            })}
          </nav>
        </InvestorDialog>
      )}

      {dialog === 'account' && (
        <InvestorDialog id="investor-account-dialog" title={confirmingSignOut ? 'Confirm sign out' : 'Investor profile'} close={closeAccount}>
          {confirmingSignOut ? (
            <>
              <p>Sign out of the Stock Playground workspace?</p>
              <div className="inv-confirm-actions">
                <button type="button" className="inv-btn" data-inv-focus onClick={() => setConfirmingSignOut(false)}>Stay signed in</button>
                <button type="button" className="inv-btn inv-btn-danger" onClick={confirmSignOut}>Confirm sign out</button>
              </div>
            </>
          ) : (
            <>
              <p className="inv-profile-name">{user?.fullName}</p>
              <p className="inv-muted">{user?.email} · {user?.role}</p>
              <button type="button" className="inv-btn" data-inv-focus onClick={requestSignOut}>Sign out</button>
              <section className="inv-notifications" aria-labelledby="inv-notifications-title">
                <h3 id="inv-notifications-title">Notifications</h3>
                <MarketNews />
              </section>
            </>
          )}
        </InvestorDialog>
      )}
    </InvestorAccountContext.Provider>
  )
}
