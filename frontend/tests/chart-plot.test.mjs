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

const start = Date.parse('2026-03-01T22:30:00Z')
const rows = Array.from({ length: 8 }, (_, i) => {
  const close = 100 + i * 4 + (i === 7 ? 0.5 : 0)
  return {
    startedAt: new Date(start + i * 60_000).toISOString(),
    open: close - 1, high: close + 2, low: close - 3, close, volume: 10 + i,
    sma: close - 0.5, rsi: 50 + i, macd: i - 4, signal: i - 5, histogram: 1,
  }
})
const render = async (props = {}) => {
  const { Plot } = await load('Plot')
  return renderToStaticMarkup(createElement(Plot, {
    rows, style: 'Candles', studies: { ma: true, rsi: true, macd: true }, index: null, daily: false, ...props,
  }))
}

test('price series are clipped to the price pane with a unique clip path per plot instance', async () => {
  const { Plot } = await load('Plot')
  const props = { rows, style: 'Candles', studies: { ma: true, rsi: true, macd: true }, index: null, daily: false }
  const twoUp = renderToStaticMarkup(createElement('div', null, createElement(Plot, props), createElement(Plot, props)))
  const ids = [...twoUp.matchAll(/<clipPath id="([^"]+)"/g)].map(match => match[1])
  assert.equal(ids.length, 2, 'two mounted plots each get a clipPath')
  assert.notEqual(ids[0], ids[1], 'clip ids must be unique per mounted plot')
  const first = await render()
  const ownId = first.match(/<clipPath id="([^"]+)"/)?.[1]
  assert.ok(ownId, 'clipPath rendered')
  assert.equal((first.match(/<clipPath/g) || []).length, 1)
  assert.match(first, new RegExp(`<g class="mc-price-series" clip-path="url\\(#${ownId.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\)">`))
  for (const style of ['Candles', 'Line', 'Area', 'OHLCV']) {
    const html = await render({ style })
    assert.ok(html.includes('class="mc-price-series"'), `${style} keeps clipped price series`)
    for (const key of ['ma', 'rsi', 'macd']) {
      const html2 = await render({ style, studies: { ma: key === 'ma', rsi: key === 'rsi', macd: key === 'macd' } })
      assert.ok(html2.includes('class="mc-price-series"'), `${style}/${key} keeps clipping`)
      for (const study of ['ma', 'rsi', 'macd']) {
        const expected = key === study ? 1 : 0
        assert.equal((html2.match(new RegExp(`class="mc-${study}(?:[ "]|-)`, 'g')) || []).length, expected, `${style}/${key}/${study}`)
      }
    }
  }
})

test('off-pane last-price badge is hidden and overlapping axis tick text is suppressed without losing grid lines', async () => {
  const html = await render({ priceScale: 8, index: 7 })
  assert.doesNotMatch(html, /mc-last-badge/, 'badge hidden when last price is outside the price pane')
  assert.equal((html.match(/class="mc-price-tick"/g) || []).length, 5, 'all five grid ticks retained')
  assert.equal((html.match(/class="mc-price-tick-text"/g) || []).length, 5, 'all tick labels visible when badge is hidden')

  const auto = await render({ index: 7 })
  const badge = auto.match(/<rect class="mc-last-badge" x="[^"]+" y="([^"]+)"/)
  assert.ok(badge, 'badge rendered when last price is inside the price pane')
  const badgeCenter = Number(badge[1]) + 8
  let suppressed = 0, shown = 0
  for (const match of auto.matchAll(/<g class="mc-price-tick"><line class="mc-grid" x2="[^"]+" y1="([^"]+)" y2="[^"]+"><\/line>(.*?)<\/g>/g)) {
    const tickY = Number(match[1])
    const overlaps = tickY >= badgeCenter - 11 && tickY <= badgeCenter + 15
    const hasText = match[2].includes('mc-price-tick-text')
    if (overlaps) { suppressed++; assert.equal(hasText, false, `overlapping tick at ${tickY} must hide text`) }
    else { shown++; assert.equal(hasText, true, `non-overlapping tick at ${tickY} keeps text`) }
  }
  assert.ok(suppressed > 0, 'fixture must exercise a tick overlapping the badge')
  assert.ok(shown > 0, 'some non-overlapping tick labels remain')
})

test('API timestamps without milliseconds map to the equivalent fixed slot instant', async () => {
  const row = {
    startedAt: '2026-12-18T00:00:00Z', open: 247.07, high: 307.16, low: 204.69, close: 211.63, volume: 35492,
    sma: 211.63, rsi: null, macd: null, signal: null, histogram: null,
  }
  const html = await render({
    rows: [row], timeSlots: ['2026-12-18T00:00:00.000Z'], daily: true,
    studies: { ma: true, rsi: false, macd: false },
  })
  assert.equal((html.match(/<g fill="#[0-9a-f]{6}">/g) || []).length, 1, 'one candle group is rendered in its matching slot')
  assert.match(html, /class="mc-price-axis" role="slider"/, 'price axis is present for the matched candle')
  assert.match(html, /C <b[^>]*>211\.63<\/b>/, 'readout uses the matched candle close')
})

test('price-axis slider is an HTML element inside a positioned plot wrapper that ends at the price pane', async () => {
  const html = await render()
  assert.match(html, /<div class="mc-plot-wrap"><svg/)
  assert.match(html, /<div class="mc-price-axis" role="slider"/)
  assert.doesNotMatch(html, /<rect class="mc-price-axis"/)
  const axis = html.match(/<div class="mc-price-axis"[^>]*style="([^"]+)"/)
  assert.ok(axis, 'axis overlay has geometry styles')
  assert.match(axis[1], /height:\d+(?:\.\d+)?%/)
  assert.match(html, /aria-label="Price scale\. Drag up to stretch or down to compress; press Enter or Home to reset to automatic fit\."/)
})
