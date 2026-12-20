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

test('chart exposes a keyboard accessible price scale and auto-fit reset control', async () => {
  const { MarketChart } = await load('MarketChart')
  const html = renderToStaticMarkup(createElement(MarketChart, { stockId: 7, symbol: 'BANK', currencySymbol: 'Rs' }))
  assert.ok(html.includes('Reset price scale to auto-fit'), 'auto-fit reset control')
  assert.match(html, />Auto<\/button>/)
  assert.ok(html.includes('Drag price axis to scale'))
})

test('footer groups labeled Price and Time tap controls with Auto selected only for auto-fit', async () => {
  const { MarketChart } = await load('MarketChart')
  const html = renderToStaticMarkup(createElement(MarketChart, { stockId: 7, symbol: 'BANK', currencySymbol: 'Rs' }))
  assert.match(html, /role="group" aria-label="Price scale"/)
  assert.match(html, /role="group" aria-label="Time zoom"/)
  assert.match(html, />Price<\/span>/)
  assert.match(html, />Time<\/span>/)
  const auto = html.match(/<button[^>]*>Auto<\/button>/)?.[0]
  assert.ok(auto, 'Auto button present')
  assert.match(auto, /aria-pressed="true"/, 'Auto selected while auto-fit is active')
  assert.match(auto, /aria-label="Reset price scale to auto-fit"/)
  const compress = html.match(/<button[^>]*>Compress<\/button>/)?.[0]
  const stretch = html.match(/<button[^>]*>Stretch<\/button>/)?.[0]
  assert.ok(compress && stretch, 'Compress and Stretch tap controls present')
  assert.match(compress, /aria-label="Compress price scale"/)
  assert.match(stretch, /aria-label="Stretch price scale"/)
  assert.doesNotMatch(compress, /aria-pressed/)
  assert.doesNotMatch(stretch, /aria-pressed/)
  for (const label of ['Zoom out', 'Zoom in']) assert.ok(html.includes(`aria-label="${label}"`), label)
})

test('plot renders the draggable price-axis slider with current automatic value', async () => {
  const { Plot } = await load('Plot')
  const rows = [{ startedAt: '2026-03-01T22:30:00Z', open: 19, close: 19, high: 19, low: 19, volume: 0, sma: null, rsi: null, macd: null, signal: null, histogram: null }]
  const html = renderToStaticMarkup(createElement(Plot, { rows, style: 'Candles', studies: { ma: true, rsi: false, macd: false }, index: null, daily: false }))
  assert.ok(html.includes('mc-price-axis'))
  assert.ok(html.includes('aria-label="Price scale. Drag up to stretch or down to compress; press Enter or Home to reset to automatic fit."'))
  assert.ok(html.includes('role="slider"'))
  assert.ok(html.includes('aria-valuetext="Automatic fit"'))
  assert.ok(html.includes('tabindex="0"'))
})
