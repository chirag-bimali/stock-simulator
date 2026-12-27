import { createServer } from 'node:http'
import { readFile } from 'node:fs/promises'
import { basename, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const frontend = fileURLToPath(new URL('../', import.meta.url))
const dist = join(frontend, 'dist')
const port = Number(process.env.PORT ?? 5197)

function browserFixtures() {
  const user = {
    id: 1, fullName: 'Mina Rai', email: 'mina@example.invalid', role: 'Investor',
    walletBalance: 25000, joinedAt: '2026-01-01T00:00:00Z', isBot: false,
  }
  const role = new URLSearchParams(location.search).get('role')
  if (['Investor', 'Admin', 'Officer', 'Company'].includes(role)) user.role = role
  const stock = {
    id: 1, symbol: 'TST', companyName: 'Fixture Energy', sector: 'Energy', currentPrice: 12.5,
    previousClose: 12.25, changePercent: 2.04, totalShares: 100000, volumeToday: 410,
    dayHigh: 12.75, dayLow: 12.1,
  }
  const order = (id, status, quantity, filledQuantity, side = 'Buy') => ({
    id, stockId: 1, symbol: stock.symbol, side, type: 'Limit', status, quantity, filledQuantity,
    limitPrice: 12.5, filledAmount: filledQuantity * 12.5, createdAt: '2026-12-24T05:30:00Z',
  })
  const activeOrders = [order(101, 'PartiallyFilled', 10, 3, 'Sell'), order(102, 'Open', 6, 0)]
  const allOrders = [
    ...activeOrders,
    order(103, 'Filled', 2, 2),
    order(104, 'Cancelled', 8, 5, 'Sell'),
  ]
  const executions = [
    { id: 901, stockId: 1, symbol: stock.symbol, quantity: 3, price: 12.5, totalValue: 37.5, buyerName: 'Other Investor', sellerName: user.fullName, tradedAt: '2026-12-24T05:31:00Z', side: 'Sell', type: 'Limit' },
    { id: 902, stockId: 1, symbol: stock.symbol, quantity: 2, price: 12.4, totalValue: 24.8, buyerName: user.fullName, sellerName: 'Other Investor', tradedAt: '2026-12-24T05:29:00Z', side: 'Buy', type: 'Limit' },
    { id: 903, stockId: 1, symbol: stock.symbol, quantity: 1, price: 12.3, totalValue: 12.3, buyerName: user.fullName, sellerName: user.fullName, tradedAt: '2026-12-24T05:28:00Z', side: 'Buy', type: 'Market' },
  ]
  const publicIpos = [
    {
      id: 21, companyName: 'Fixture Solar', symbol: 'FXS', sector: 'Renewable Energy',
      description: 'A local solar power project offering.', contactEmail: 'solar@example.invalid', contactPhone: '9800000011',
      totalShares: 10000, sharesApplied: 2400, pricePerShare: 12.5, status: 'Open',
      submittedAt: '2026-12-10T07:30:00Z', proposedOpenDate: '2026-12-20', openDate: '2026-12-20',
      openedAt: '2026-12-20T00:00:00Z', allottedAt: null, rejectionReason: '',
      mySharesRequested: 0, mySharesAllotted: 0, myApplicationStatus: '',
    },
    {
      id: 22, companyName: 'Fixture Wind', symbol: 'FXW', sector: 'Renewable Energy',
      description: 'A verified local wind project.', contactEmail: 'wind@example.invalid', contactPhone: '9800000022',
      totalShares: 8000, sharesApplied: 0, pricePerShare: 10, status: 'Upcoming',
      submittedAt: '2026-12-12T08:00:00Z', proposedOpenDate: '2027-01-15', openDate: '2027-01-15',
      openedAt: null, allottedAt: null, rejectionReason: '',
      mySharesRequested: 0, mySharesAllotted: 0, myApplicationStatus: '',
    },
    {
      id: 23, companyName: 'Fixture Geothermal', symbol: 'FXG', sector: 'Energy',
      description: 'A completed geothermal offering.', contactEmail: 'geo@example.invalid', contactPhone: '9800000033',
      totalShares: 6000, sharesApplied: 7200, pricePerShare: 15, status: 'Allotted',
      submittedAt: '2026-11-01T07:00:00Z', proposedOpenDate: '2026-11-20', openDate: '2026-11-20',
      openedAt: '2026-11-20T00:00:00Z', allottedAt: '2026-11-28T00:00:00Z', rejectionReason: '',
      mySharesRequested: 100, mySharesAllotted: 40, myApplicationStatus: 'Allotted',
    },
  ]
  const requestedDepth = Number(new URLSearchParams(location.search).get('bookDepth') ?? 60)
  const depthCount = Number.isSafeInteger(requestedDepth) && requestedDepth >= 0 ? Math.min(requestedDepth, 60) : 60
  const depth = {
    stockId: 1, symbol: stock.symbol, currentPrice: stock.currentPrice,
    buys: Array.from({ length: depthCount }, (_, index) => ({ price: +(12.49 - index * 0.01).toFixed(2), quantity: index + 3 })),
    sells: Array.from({ length: depthCount }, (_, index) => ({ price: +(12.51 + index * 0.01).toFixed(2), quantity: index + 2 })),
  }
  const candles = (seconds, count) => {
    const step = seconds * 1000
    const latest = Math.floor(Date.now() / step) * step
    return Array.from({ length: count }, (_, index) => {
      const close = 12.25 + Math.sin(index / 4) * 0.2 + index * 0.001
      return {
        startedAt: new Date(latest - (count - index) * step).toISOString(),
        open: close - 0.04, high: close + 0.08, low: close - 0.07, close, volume: (index + 1) * 13,
      }
    })
  }

  localStorage.setItem('stock_playground_token', 'isolated-local-fixture')
  localStorage.setItem('stock_playground_user', JSON.stringify(user))
  window.__taskDeskFixture = { calls: [], cancelCount: 0, orderSubmissions: [] }
  window.fetch = async (input, options = {}) => {
    const url = new URL(typeof input === 'string' ? input : input.url, location.href)
    const path = url.pathname.replace(/^\/api/, '')
    const method = (options.method ?? 'GET').toUpperCase()
    const state = window.__taskDeskFixture
    state.calls.push({ method, path })
    const json = (body, status = 200) => Response.json(body, { status })

    if (path === '/market/settings') return json({ code: 'NPR', symbol: 'Rs.' })
    if (path === '/auth/me') return json(user)
    if (path === '/market/stocks') return json([stock])
    if (path === '/market/news') return json([])
    if (path === '/admin/stats') return json({
      totalUsers: 2, totalInvestors: 1, totalStocks: 1, openIpos: 1,
      ordersToday: 2, tradesToday: 1, tradedValueToday: 37.5, pendingOrders: 1,
    })
    if (path === '/admin/users') return json([
      { ...user },
      { ...user, id: 2, fullName: 'Fixture Investor', email: 'investor@example.invalid', role: 'Investor' },
    ])
    if (path === '/officer/ipos') return json([{
      id: 7, companyName: 'Fixture Hydro', symbol: 'FXH', sector: 'Energy', description: 'Local officer review fixture.',
      contactEmail: 'fixture@example.invalid', contactPhone: '9800000000', totalShares: 1000, sharesApplied: 0,
      pricePerShare: 12.5, status: 'Submitted', submittedAt: '2026-12-24T05:30:00Z',
      proposedOpenDate: '2027-01-15', openDate: null, openedAt: null, allottedAt: null, rejectionReason: '',
      mySharesRequested: 0, mySharesAllotted: 0, myApplicationStatus: '',
    }])
    if (path === '/investor/portfolio') return json({
      totalValue: 125, totalProfitLoss: 8, totalProfitLossPercent: 6.84,
      realizedProfitLoss: 0, unrealizedProfitLoss: 8, salesWithoutCostBasis: 0,
      holdings: [{ stockId: 1, symbol: stock.symbol, companyName: stock.companyName, quantity: 10, averageBuyPrice: 11.7, currentPrice: 12.5, currentValue: 125, profitLoss: 8 }],
    })
    if (path === '/investor/wallet') return json({ balance: 25000, deposits: [] })
    if (path === '/investor/ipos' && method === 'GET') return json(publicIpos)
    if (path === '/investor/ledger' || path === '/investor/wallet/payment-attempts' || path === '/investor/equity-curve' || path === '/company/applications') return json([])
    if (path === '/investor/wallet/payment-providers') return json({ providers: [
      { provider: 'ESewa', enabled: false, message: 'Sandbox credentials are not configured in this isolated fixture.' },
      { provider: 'Khalti', enabled: false, message: 'Sandbox credentials are not configured in this isolated fixture.' },
    ] })
    if (path === '/investor/orders/open') return json(activeOrders.filter(item => ['Open', 'PartiallyFilled'].includes(item.status)))
    if (path === '/investor/orders' && method === 'POST') {
      const submitted = JSON.parse(options.body)
      state.orderSubmissions.push(submitted)
      return json({ order: { ...submitted, id: 105, symbol: stock.symbol, status: 'Filled', filledQuantity: submitted.quantity, filledAmount: submitted.quantity * stock.currentPrice, createdAt: '2026-12-25T05:30:00Z' } })
    }
    if (path === '/investor/orders') return json(allOrders)
    if (path === '/investor/trades') return json(executions)
    if (path === '/market/stocks/1/orderbook') return json(depth)
    if (path === '/market/stocks/1/candles') {
      const seconds = Number(url.searchParams.get('seconds') ?? 900)
      const count = Number(url.searchParams.get('count') ?? 72)
      return json(candles(seconds, count))
    }
    if (path === '/market/stocks/1/candle-history') {
      const seconds = Number(url.searchParams.get('seconds') ?? 900)
      const count = Number(url.searchParams.get('count') ?? 72)
      const end = Date.parse(url.searchParams.get('before') ?? '')
      if (!Number.isFinite(end)) return json({ message: 'Bad fixture boundary' }, 400)
      return json({ startUtc: new Date(end - count * seconds * 1000).toISOString(), endUtc: new Date(end).toISOString(), candles: [], previousTradeBucketUtc: null })
    }
    if (path === '/investor/orders/101/cancel' && method === 'POST') {
      state.cancelCount++
      activeOrders[0].status = 'Cancelled'
      allOrders[0].status = 'Cancelled'
      return json(allOrders[0])
    }
    return json({ message: `Unmocked fixture request: ${method} ${path}` }, 404)
  }
}

const html = (await readFile(join(dist, 'index.html'), 'utf8'))
  .replace('<head>', `<head><script>(${browserFixtures.toString()})()</script>`)
const server = createServer(async (req, res) => {
  const pathname = new URL(req.url ?? '/', 'http://localhost').pathname
  if (pathname.startsWith('/assets/')) {
    const name = basename(pathname)
    if (!/^[\w.-]+$/.test(name)) { res.writeHead(400).end(); return }
    try {
      const file = await readFile(join(dist, 'assets', name))
      res.setHeader('content-type', name.endsWith('.css') ? 'text/css' : 'text/javascript')
      res.end(file)
    } catch { res.writeHead(404).end() }
    return
  }
  if (pathname.startsWith('/api/')) { res.writeHead(403).end('API calls must be intercepted by the isolated fixture.'); return }
  res.setHeader('content-type', 'text/html; charset=utf-8')
  res.end(html)
})

server.listen(port, '127.0.0.1', () => console.log(`Task Desk local fixture ready at http://127.0.0.1:${port}`))
