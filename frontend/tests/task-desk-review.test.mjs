import test from 'node:test'
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'

const read = path => readFile(new URL(path, import.meta.url), 'utf8')

const [marketCss, orders, globalCss, ipoCss, dashboard, portfolio, wallet, packageJson] = await Promise.all([
  read('../src/features/investor/market/terminal.css'),
  read('../src/features/investor/pages/OrdersPage.tsx'),
  read('../src/shared/ui/index.css'),
  read('../src/features/investor/ipo-offering.css'),
  read('../src/features/investor/pages/InvestorDashboard.tsx'),
  read('../src/features/investor/pages/PortfolioPage.tsx'),
  read('../src/features/investor/pages/WalletPage.tsx'),
  read('../package.json'),
])

const manifest = JSON.parse(packageJson)

test('wide Market reserves a narrow book and restores plot width while keeping all panels in one row', () => {
  assert.match(marketCss, /grid-template-columns:\s*202px\s+minmax\(460px,\s*1fr\)\s+302px/)
  assert.match(marketCss, /grid-template-areas:\s*"book chart ticket"/)
})

test('mobile active orders group identity, remaining shares, status and Manage while retaining desktop table', () => {
  assert.match(orders, /task-orders-mobile-head[\s\S]*task-orders-mobile-action/)
  assert.match(orders, /task-orders-desktop/)
  assert.match(orders, /aria-label=\{`Manage order \$\{order\.id\}`\}/)
  assert.match(globalCss, /\.task-orders-card/)
})

test('IPO outer content starts at the shared gutter without altering its inner layout', () => {
  assert.match(ipoCss, /max-width:\s*none/)
  assert.match(ipoCss, /\.ipo-layout\s*\{[^}]*grid-template-columns:\s*176px minmax\(0, 722px\)/s)
})

test('dashboard emphasizes its existing total worth and Portfolio uses three desktop metric columns', async () => {
  assert.match(dashboard, /featuredFirst/)
  assert.match(portfolio, /columns=\{3\}/)
  assert.match(await read('../src/shared/ui/parts.tsx'), /columns\?:\s*3\s*\|\s*4/)
})

test('Portfolio presents compact labelled holding rows on phones and retains the desktop table', () => {
  assert.match(portfolio, /portfolio-holdings-mobile/)
  assert.match(portfolio, /hidden[^\n]*sm:block|hidden sm:block/)
  for (const label of ['Qty', 'Avg buy', 'Now', 'Value', 'Profit / loss']) assert.ok(portfolio.includes(label))
})

test('Wallet keeps the sandbox state visible while making long eSewa setup help collapsible', () => {
  assert.match(wallet, /Official eSewa ePay sandbox/)
  assert.match(wallet, /<details[^>]*className="wallet-setup-help"/)
  assert.match(wallet, /<summary>Sandbox login &amp; setup help<\/summary>/)
})

test('Company mobile current-page control shrinks before the profile hit target', () => {
  assert.match(globalCss, /\.workspace-menu-trigger\s*\{[^}]*flex:\s*1 1 0/)
  assert.match(globalCss, /\.workspace-menu-trigger span\s*\{[^}]*max-width:\s*100%/)
  assert.match(globalCss, /\.workspace-account\s*\{[^}]*flex:\s*none/)
})

test('Orders restores stronger section title and table type hierarchy', () => {
  assert.equal((orders.match(/className="task-orders-card"/g) ?? []).length, 3)
  assert.match(globalCss, /\.task-orders-card[^}]*font-size:\s*18px/)
  assert.match(globalCss, /\.task-orders-card \.th[^}]*font-size:\s*14px/)
})

test('browser checks use a declared local dev dependency and one reproducible npm script', () => {
  assert.ok(manifest.devDependencies.playwright, 'Playwright should be a test-only dependency')
  assert.equal(manifest.dependencies.playwright, undefined, 'Playwright must not be a production dependency')
  assert.equal(manifest.scripts['browser:install'], 'playwright install chromium')
  assert.equal(manifest.scripts['test:browser'], 'npm run build && node tests/task-desk-functional.mjs && node tests/book-keyboard.mjs')
})
