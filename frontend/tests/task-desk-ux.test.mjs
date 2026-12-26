import test from 'node:test'
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'

const read = path => readFile(new URL(path, import.meta.url), 'utf8')
const [appShell, investorShell, globalCss, marketCss, marketPage, book, ticket, ordersPage] = await Promise.all([
  read('../src/shared/ui/AppShell.tsx'),
  read('../src/features/investor/InvestorShell.tsx'),
  read('../src/shared/ui/index.css'),
  read('../src/features/investor/market/terminal.css'),
  read('../src/features/investor/pages/MarketPage.tsx'),
  read('../src/features/investor/market/Book.tsx'),
  read('../src/features/investor/market/Ticket.tsx'),
  read('../src/features/investor/pages/OrdersPage.tsx'),
])

function has(source, expression, message) {
  assert.ok(expression.test(source), message)
}

test('all workspace routes share the 16px desktop and 12px mobile content rail', () => {
  has(appShell, /className="app-main/, 'role shell should use the shared content rail')
  has(investorShell, /className=\{market \? 'app-main/, 'investor shell should use the shared content rail')
  has(globalCss, /\.app-main\s*\{[^}]*padding:\s*24px 16px/, 'desktop outer gutter should be 16px')
  has(globalCss, /@media\s*\(max-width:\s*700px\)[\s\S]*?\.app-main\s*\{\s*padding:\s*16px 12px/, 'mobile outer gutter should be 12px')
})

test('desktop shell keeps brand, horizontal role navigation and profile in a top row with confirmed sign-out', () => {
  has(appShell, /className="workspace-header"/, 'role shell needs the top row')
  assert.ok(appShell.includes('className={`workspace-nav'), 'role shell needs horizontal navigation')
  has(appShell, /className="workspace-profile"/, 'role shell needs a profile control')
  has(appShell, /Confirm sign out/, 'role shell must confirm before signing out')
  has(investorShell, /Confirm sign out/, 'investor profile must confirm before signing out')
  has(investorShell, /aria-labelledby=\{`\$\{id\}-title`\}/, 'investor sign-out overlay needs an accessible title')
})

test('the Market still renders the existing chart and moves to chart-first before a narrow three-column layout', () => {
  has(marketPage, /<MarketChart\s+stockId=/, 'Market must retain its live chart component')
  has(marketCss, /grid-template-columns:\s*202px\s+minmax\(460px,\s*1fr\)\s+302px/, 'wide desktop should follow Task Desk book/chart/ticket proportions')
  has(marketCss, /@media\s*\(min-width:\s*861px\)\s*and\s*\(max-width:\s*1100px\)[\s\S]*?grid-template-areas:\s*"chart chart"\s*"book ticket"/, 'narrow layout must place chart before book and ticket')
})

test('market depth is chart-height, scrollable and labelled with regular tabular quote rows', () => {
  has(marketCss, /\.mt-book\s*\{[^}]*height:\s*clamp\(/, 'book should have a stable height matching the plot')
  has(marketCss, /\.mt-depth\s*\{[^}]*overflow:\s*auto/, 'only order-book depth should scroll')
  has(marketCss, /\.mt-level\s*\{[^}]*font-variant-numeric:\s*tabular-nums/, 'quote values should use tabular figures')
  has(book, /<h3[^>]*>\{ask \? 'Asks' : 'Bids'\}<\/h3>/, 'each side needs a visible label')
  has(book, /<small>Price \(/, 'price column should be labelled')
  has(book, /<small>Shares<\/small>/, 'share quantity column should be labelled')
})

test('the ticket shows owned shares independently from Buy/Sell available cash or shares', () => {
  has(ticket, /ownedShares:\s*number/, 'ticket needs the portfolio share count')
  has(ticket, /Shares owned/, 'owned shares must be visible at trade decision time')
  has(ticket, /Available \{side===/, 'available amount must remain visible')
})

test('Orders separates active, closed history and executions with review-before-cancel actions', () => {
  for (const label of ['Active orders', 'Order history', 'Executions', 'Remaining', 'Manage', 'Review cancellation', 'Confirm cancellation']) {
    assert.ok(ordersPage.includes(label), `Orders page missing ${label}`)
  }
  has(ordersPage, /trade\.id/, 'executions need a real execution identifier from the API')
  has(ordersPage, /remainingShares\(order\)/, 'active and closed rows need unfilled-share counts')
})
