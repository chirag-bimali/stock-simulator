import test from 'node:test'
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { createServer } from 'vite'
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router'
import { currentInvestorLink, investorLinks, isInvestorLinkActive } from '../src/features/investor/navigation.ts'

const root = new URL('../', import.meta.url).pathname
const css = await readFile(new URL('../src/features/investor/InvestorShell.css', import.meta.url), 'utf8')
const shellSource = await readFile(new URL('../src/features/investor/InvestorShell.tsx', import.meta.url), 'utf8')

Object.defineProperty(globalThis, 'localStorage', {
  configurable: true,
  value: {
    getItem(key) {
      if (key === 'stock_playground_token') return 'test-token'
      if (key === 'stock_playground_user') return JSON.stringify({
        id: 1, email: 'sita@exchange.test', fullName: 'Sita Karki', role: 'Investor', walletBalance: 1000,
      })
      return null
    },
    setItem() {},
    removeItem() {},
  },
})

const server = await createServer({
  root,
  configFile: false,
  server: { middlewareMode: true, hmr: false, watch: null },
  optimizeDeps: { noDiscovery: true },
})
test.after(() => server.close())

const { AppProvider } = await server.ssrLoadModule('/src/shared/lib/appContext.tsx')
const { default: InvestorShell } = await server.ssrLoadModule('/src/features/investor/InvestorShell.tsx')

async function renderAt(pathname) {
  const rootRoute = createRootRoute({ component: () => createElement(AppProvider, null, createElement(Outlet)) })
  const investorRoute = createRoute({ getParentRoute: () => rootRoute, path: '/investor', component: InvestorShell })
  const market = createRoute({ getParentRoute: () => investorRoute, path: '/market', component: () => null })
  const ipo = createRoute({ getParentRoute: () => investorRoute, path: '/ipo', component: () => null })
  const ipoApply = createRoute({ getParentRoute: () => investorRoute, path: '/ipo/$ipoId/apply', component: () => null })
  const portfolio = createRoute({ getParentRoute: () => investorRoute, path: '/portfolio', component: () => null })
  const orders = createRoute({ getParentRoute: () => investorRoute, path: '/orders', component: () => null })
  const wallet = createRoute({ getParentRoute: () => investorRoute, path: '/wallet', component: () => null })
  const leaderboard = createRoute({ getParentRoute: () => investorRoute, path: '/leaderboard', component: () => null })
  const router = createRouter({
    routeTree: rootRoute.addChildren([investorRoute.addChildren([market, ipo, ipoApply, portfolio, orders, wallet, leaderboard])]),
    history: createMemoryHistory({ initialEntries: [pathname] }),
  })
  await router.load()
  return renderToStaticMarkup(createElement(RouterProvider, { router }))
}

function currentHrefs(html) {
  return [...html.matchAll(/<a\s([^>]*aria-current="page"[^>]*)>/g)]
    .map((match) => match[1].match(/href="([^"]+)"/)?.[1])
}

test('investor navigation lists all seven pages in approved order', () => {
  assert.deepEqual(investorLinks.map((link) => link.label), [
    'Dashboard', 'Market', 'IPO', 'Portfolio', 'Orders', 'Wallet', 'Leaderboard',
  ])
})

test('dashboard is exact while other pages own their nested routes', () => {
  const dashboard = investorLinks[0]
  const ipo = investorLinks[2]
  assert.equal(isInvestorLinkActive('/investor', dashboard), true)
  assert.equal(isInvestorLinkActive('/investor/market', dashboard), false)
  assert.equal(isInvestorLinkActive('/investor/ipo/42/apply', ipo), true)
  assert.equal(isInvestorLinkActive('/investor/market', ipo), false)
})

test('the current page label follows nested IPO applications', () => {
  assert.equal(currentInvestorLink('/investor/ipo').label, 'IPO')
  assert.equal(currentInvestorLink('/investor/ipo/42/apply').label, 'IPO')
  assert.equal(currentInvestorLink('/investor/market').label, 'Market')
  assert.equal(currentInvestorLink('/investor/unknown').label, 'Dashboard')
})

test('only the exact Market link is current on the Market page', async () => {
  const html = await renderAt('/investor/market')
  assert.deepEqual(currentHrefs(html), ['/investor/market'])
})

test('nested IPO application marks only the IPO page current', async () => {
  const html = await renderAt('/investor/ipo/42/apply')
  assert.deepEqual(currentHrefs(html), ['/investor/ipo'])
})

test('the mobile page switcher exposes its current label and controlled dialog', async () => {
  const html = await renderAt('/investor/market')
  const button = html.match(/<button[^>]*class="inv-switcher"[^>]*>/)?.[0] ?? ''
  assert.match(button, /aria-haspopup="dialog"/)
  assert.match(button, /aria-expanded="false"/)
  assert.match(button, /aria-controls="investor-pages-dialog"/)
  const label = button.match(/aria-label="([^"]*)"/)?.[1] ?? ''
  assert.match(label, /Switch investor page/)
  assert.match(label, /Market/)
  assert.match(shellSource, /id="investor-pages-dialog"/)
})

test('every investor route, including IPO apply, marks exactly one current page', async () => {
  const cases = [
    ['/investor', '/investor', 'Dashboard'],
    ['/investor/market', '/investor/market', 'Market'],
    ['/investor/ipo', '/investor/ipo', 'IPO'],
    ['/investor/ipo/42/apply', '/investor/ipo', 'IPO'],
    ['/investor/portfolio', '/investor/portfolio', 'Portfolio'],
    ['/investor/orders', '/investor/orders', 'Orders'],
    ['/investor/wallet', '/investor/wallet', 'Wallet'],
    ['/investor/leaderboard', '/investor/leaderboard', 'Leaderboard'],
  ]
  for (const [path, href, label] of cases) {
    const html = await renderAt(path)
    assert.deepEqual(currentHrefs(html), [href], path)
    const button = html.match(/<button[^>]*class="inv-switcher"[^>]*>/)?.[0] ?? ''
    assert.match(button, new RegExp(`aria-label="Switch investor page \\(current page: ${label}\\)"`), path)
  }
})

test('header controls expose explicit accessible names', async () => {
  const html = await renderAt('/investor/market')
  const brand = html.match(/<a[^>]*class="inv-brand"[^>]*>/)?.[0] ?? ''
  assert.match(brand, /aria-label="Stock Playground dashboard"/)
  const balance = html.match(/<a[^>]*class="inv-balance[^"]*"[^>]*>/)?.[0] ?? ''
  assert.match(balance, /aria-label="Virtual balance and wallet"/)
  const avatar = html.match(/<button[^>]*class="inv-avatar[^"]*"[^>]*>/)?.[0] ?? ''
  assert.match(avatar, /aria-label="Investor profile and notifications"/)
  assert.match(html, /<nav[^>]*class="inv-links"[^>]*aria-label="Investor pages"/)
  assert.match(shellSource, /<nav className="inv-menu" aria-label="Switch page">/)
  assert.match(shellSource, /aria-label=\{`Close \$\{title\}`\}/)
})

test('the modal dialog centers compactly against the viewport despite Tailwind reset', () => {
  const rule = css.match(/\.inv-dialog\s*\{([^}]*)\}/)?.[1] ?? ''
  assert.match(rule, /margin:\s*auto/)
  assert.match(rule, /position:\s*fixed/)
  assert.match(rule, /inset:\s*0/)
  assert.match(rule, /width:\s*min\(410px,\s*calc\(100%\s*-\s*24px\)\)/)
  assert.match(rule, /height:\s*fit-content/)
  assert.match(rule, /max-height:\s*85dvh/)
  assert.match(shellSource, /className="inv-dialog"/)
})

test('the compact header hides the brand text and balance while keeping the 30px logo visible', async () => {
  const html = await renderAt('/investor/market')
  assert.match(html, /class="inv-logo"/)
  assert.match(html, /class="inv-brand-text"/)
  assert.match(css, /\.inv-brand-text/)
  assert.doesNotMatch(css, /\.inv-brand\s+span\s*\{[^}]*display:\s*none/)
  const logo = css.match(/\.inv-logo\s*\{([^}]*)\}/)?.[1] ?? ''
  assert.match(logo, /width:\s*30px/)
  assert.match(logo, /height:\s*30px/)
  const compact = css.slice(css.indexOf('@media (max-width: 860px)'))
  assert.match(compact, /\.inv-balance,\s*\.inv-brand-text\s*\{[^}]*display:\s*none/)
  assert.doesNotMatch(compact, /\.inv-logo\s*\{[^}]*display:\s*none/)
})

test('the 1150px breakpoint replaces desktop links with the switcher', () => {
  const desktop = css.slice(css.indexOf('@media (max-width: 1150px)'), css.indexOf('@media (max-width: 860px)'))
  assert.match(desktop, /\.inv-header\s*\{[^}]*height:\s*58px/)
  assert.match(desktop, /\.inv-links\s*\{[^}]*display:\s*none/)
  assert.match(desktop, /\.inv-switcher\s*\{[^}]*display:\s*flex/)
})

test('the narrow header lets the current page label shrink instead of overflowing', () => {
  const switcher = css.match(/\.inv-switcher\s*\{([^}]*)\}/)?.[1] ?? ''
  const label = css.match(/\.inv-switcher b\s*\{([^}]*)\}/)?.[1] ?? ''
  assert.match(switcher, /min-width:\s*0/)
  assert.match(label, /overflow:\s*hidden/)
  assert.match(label, /text-overflow:\s*ellipsis/)
  assert.match(label, /white-space:\s*nowrap/)
})
