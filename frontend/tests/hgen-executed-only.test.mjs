import test from 'node:test'
import assert from 'node:assert/strict'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { createServer } from 'vite'
import { fileURLToPath } from 'node:url'
import { allowsSyntheticHistory, syntheticHistoryPath, syntheticHistoryRequested } from '../src/features/investor/market/chart/history.ts'

const root = fileURLToPath(new URL('../', import.meta.url))
const server = await createServer({ root, configFile: false, server: { middlewareMode: true, hmr: false, watch: null }, optimizeDeps: { noDiscovery: true } })
test.after(() => server.close())
const load = name => server.ssrLoadModule(`/src/features/investor/market/chart/${name}.tsx`)

test('HGEN is executed-trades-only while other listings keep synthetic history', () => {
  for (const symbol of ['HGEN', 'hgen', ' HGEN ']) {
    assert.equal(allowsSyntheticHistory(symbol), false, symbol)
    assert.equal(syntheticHistoryRequested(true, symbol), false, symbol)
    assert.equal(syntheticHistoryPath(9, symbol, new URLSearchParams({ seconds: '60', limit: '300' })), null, symbol)
  }
  for (const symbol of ['BANK', 'HGEN2', 'TEST']) {
    assert.equal(allowsSyntheticHistory(symbol), true, symbol)
    assert.equal(syntheticHistoryRequested(true, symbol), true, symbol)
    assert.equal(syntheticHistoryPath(7, symbol, new URLSearchParams({ seconds: '60', limit: '300' })),
      '/market/stocks/7/demo-candles?seconds=60&limit=300', symbol)
  }
  assert.equal(syntheticHistoryRequested(false, 'BANK'), false)
})

test('HGEN chart has no synthetic control and still exposes live executed candles', async () => {
  const { MarketChart } = await load('MarketChart')
  const html = renderToStaticMarkup(createElement(MarketChart, { stockId: 9, symbol: 'HGEN', currencySymbol: 'Rs' }))
  assert.doesNotMatch(html, />History<\/button>/)
  assert.doesNotMatch(html, /mc-history-control|mc-history-caption|Synthetic history/)
  for (const label of ['HGEN', '1m', '5m', '15m', '30m', '1H', '4H', '1D', 'Loading candles', 'Zoom in', 'Expand chart']) {
    assert.ok(html.includes(label), label)
  }
})

test('other listings still offer synthetic history alongside live candles', async () => {
  const { MarketChart } = await load('MarketChart')
  const html = renderToStaticMarkup(createElement(MarketChart, { stockId: 7, symbol: 'BANK', currencySymbol: 'Rs' }))
  assert.match(html, />History<\/button>/)
  assert.ok(html.includes('Loading candles'))
})
