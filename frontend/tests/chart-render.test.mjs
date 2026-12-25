import test from 'node:test'
import assert from 'node:assert/strict'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { createServer } from 'vite'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('../', import.meta.url))
const server = await createServer({ root, configFile: false, server: { middlewareMode: true, hmr: false, watch: null }, optimizeDeps: { noDiscovery: true } })
test.after(() => server.close())
const load = name => server.ssrLoadModule(`/src/features/investor/market/chart/${name}.tsx`)
test('market chart exposes the approved ranges, styles and accessible controls while loading', async () => {
  const { MarketChart } = await load('MarketChart')
  const html = renderToStaticMarkup(createElement(MarketChart, { stockId: 7, symbol: 'BANK', currencySymbol: 'Rs' }))
  for (const label of ['BANK','Rs','1m','5m','15m','30m','1H','4H','1D','Candles','Line','Area','OHLCV','Zoom in','Expand chart','Loading executed trades']) assert.ok(html.includes(label), label)
})
test('history is opt-in and available for every stock symbol', async () => {
  const { MarketChart } = await load('MarketChart')
  for (const symbol of ['BANK', 'HGEN']) {
    const html = renderToStaticMarkup(createElement(MarketChart, { stockId: 7, symbol, currencySymbol: 'Rs' }))
    assert.match(html, />History<\/button>.*Expand chart/, symbol)
    assert.doesNotMatch(html, /mc-history-caption/, symbol)
  }
})
test('chart heading uses the company name with symbol fallback', async () => {
  const { MarketChart } = await load('MarketChart')
  for (const [companyName, title] of [['Fixture Company', 'Fixture Company'], [undefined, 'BANK']]) {
    const html = renderToStaticMarkup(createElement(MarketChart, { stockId: 7, symbol: 'BANK', companyName, currencySymbol: 'Rs' }))
    assert.ok(html.includes(`<h2>${title}</h2>`), title)
  }
})
test('flat single candle renders without invalid geometry or fake volume, inspecting it shows NPT', async () => {
  const { Plot } = await load('Plot')
  const rows = [{ startedAt: '2026-03-01T22:30:00Z', open: 19, close: 19, high: 19, low: 19, volume: 0, sma: null, rsi: null, macd: null, signal: null, histogram: null }]
  for (const style of ['Candles','Line','Area','OHLCV']) {
    const html = renderToStaticMarkup(createElement(Plot, { rows, style, studies: { ma: true, rsi: true, macd: true }, index: 0, daily: false }))
    assert.doesNotMatch(html, /NaN|Infinity/); assert.match(html, /04:15/); assert.match(html, /19\.00/)
    for (const label of ['SMA 14','RSI 14','MACD 12/26/9','VOL']) assert.ok(html.includes(label), label)
  }
})
