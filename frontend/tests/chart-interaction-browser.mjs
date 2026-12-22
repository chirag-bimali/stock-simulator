// Isolated browser regression: CHROME_BIN=/path/to/chrome node tests/chart-interaction-browser.mjs
// Builds the real chart with a paginated synthetic-history fixture; no app or exchange.
import { build } from 'vite'
import { mkdtemp, writeFile, rm, readFile } from 'node:fs/promises'
import { execFile, spawn } from 'node:child_process'
import { promisify } from 'node:util'
import { join } from 'node:path'
import { tmpdir } from 'node:os'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { createServer } from 'node:http'
import { createServer as createNetServer } from 'node:net'
import { once } from 'node:events'
import assert from 'node:assert/strict'

async function scenario() {
  const sleep = n => new Promise(resolve => setTimeout(resolve, n))
  async function until(fn, label = String(fn), tries = 240) {
    for (let i = 0; i < tries; i++) { if (fn()) return; await sleep(20) }
    throw Error(`Missing: ${label}`)
  }
  const get = selector => document.querySelector(selector)
  const read = () => get('.mc-readout')?.textContent ?? ''
  const button = text => [...document.querySelectorAll('button')].find(b => b.textContent === text && b.getBoundingClientRect().width)
  const rects = () => get('.mc-plot').querySelectorAll('rect[opacity=".5"]').length
  const key = (key, shiftKey = false) => get('.mc-plot').dispatchEvent(new KeyboardEvent('keydown', { key, shiftKey, bubbles: true }))
  const start = Date.parse('2026-01-01T00:00:00Z'), end = Date.parse('2026-03-01T00:00:00Z')
  const startText = new Date(start).toISOString(), endText = new Date(end).toISOString()
  const historyRequests = []
  const make = (time, step) => {
    const idx = Math.round((time - start) / step)
    const close = 100 + (idx % 120) * 0.25 + Math.sin(idx) * 0.5
    const open = close + ((idx % 7) - 3) * 0.15
    return { startedAt: new Date(time).toISOString(), open, high: Math.max(open, close) + 0.4, low: Math.min(open, close) - 0.4, close, volume: 10 + idx % 50 }
  }
  window.fetch = async (url, opts) => {
    if (url.includes('/demo-candles?')) {
      const p = new URL(url, 'https://fixture.invalid').searchParams
      if (p.get('limit') !== '300') throw Error('Unbounded page')
      const step = Number(p.get('seconds')) * 1000
      const before = p.get('before')
      const top = Math.min(end, before ? Math.ceil(Date.parse(before) / step) * step : end)
      const bars = Array.from({ length: 300 }, (_, i) => make(top - (300 - i) * step, step))
        .filter(bar => Date.parse(bar.startedAt) >= start)
      historyRequests.push(url)
      return Response.json({
        source: 'Synthetic demo history', version: 'fixture', startUtc: startText, endUtc: endText,
        listedAt: '2026-02-28T23:59:59Z', candles: bars,
        nextBefore: bars.length && Date.parse(bars[0].startedAt) > start ? bars[0].startedAt : null,
      })
    }
    if (opts?.method !== 'GET' || !url.startsWith('/api/market/stocks/2/candles?')) throw Error('Unexpected request')
    return Response.json([])
  }
  try {
    window.mountChart()
    await until(() => button('History'), 'History control')
    const outside = new WheelEvent('wheel', { deltaY: 100, bubbles: true, cancelable: true })
    document.body.dispatchEvent(outside)
    if (outside.defaultPrevented) throw Error('Wheel outside chart was prevented')
    button('History').click(); await until(() => get('[role=switch]')); get('[role=switch]').click()
    await until(() => get('.mc-plot') && rects() === 72, 'synthetic chart')
    if (historyRequests.length !== 1 || !historyRequests[0].includes('limit=300')) throw Error('Wrong initial synthetic page')

    const svg = get('.mc-plot')
    const wheel = (deltaY, ctrlKey = false) => {
      const event = new WheelEvent('wheel', { deltaY, ctrlKey, bubbles: true, cancelable: true })
      if (svg.dispatchEvent(event)) throw Error('Chart wheel was not handled')
      return event
    }
    wheel(40)
    await until(() => rects() !== 72, 'smooth wheel zoom')
    if (!(rects() > 72 && rects() < 84)) throw Error(`Wheel zoom jumped too far: ${rects()}`)
    const smooth = rects()
    wheel(-100, true)
    await until(() => rects() !== smooth, 'ctrl-wheel pinch zoom')
    if (!(rects() < smooth && rects() >= 12)) throw Error(`Ctrl-wheel zoom failed: ${rects()}`)

    const axis = get('.mc-price-axis')
    if (!axis || axis.getAttribute('role') !== 'slider' || axis.getAttribute('tabindex') !== '0') throw Error('Price axis slider missing')
    if (axis.getAttribute('aria-valuetext') !== 'Automatic fit') throw Error('Price axis not automatic initially')
    const bodies = () => [...get('.mc-plot').querySelectorAll('g[fill] > rect:not([opacity])')]
    const extent = () => {
      const list = bodies().map(r => ({ y: Number(r.getAttribute('y')), h: Number(r.getAttribute('height')) }))
      return Math.max(...list.map(r => r.y + r.h)) - Math.min(...list.map(r => r.y))
    }
    const firstBody = () => { const r = bodies()[0]; return { x: r.getAttribute('x'), width: r.getAttribute('width'), y: r.getAttribute('y'), extent: extent() } }
    const pointer = (type, y, id = 9) => axis.dispatchEvent(new PointerEvent(type, {
      pointerId: id, pointerType: 'mouse', isPrimary: true, button: 0, buttons: type === 'pointerup' ? 0 : 1,
      clientX: axis.getBoundingClientRect().left + 10, clientY: y, bubbles: true, cancelable: true,
    }))
    async function dragAxis(fromY, toY) {
      pointer('pointerdown', fromY); await sleep(10)
      pointer('pointermove', (fromY + toY) / 2); await sleep(10)
      pointer('pointermove', toY); await sleep(10)
      pointer('pointerup', toY); await sleep(10)
    }
    const auto = firstBody()
    await dragAxis(160, 100)
    await until(() => axis.getAttribute('aria-valuetext') !== 'Automatic fit', 'manual stretch')
    const stretchedNow = Number(axis.getAttribute('aria-valuenow'))
    const stretched = firstBody()
    if (!(stretchedNow > 100)) throw Error(`Drag up did not stretch: ${stretchedNow}`)
    if (stretched.x !== auto.x || stretched.width !== auto.width) throw Error('Vertical drag changed horizontal geometry')
    if (stretched.extent <= auto.extent) throw Error('Stretch did not increase candle extent')
    get('button[aria-label="Reset price scale to auto-fit"]').click()
    await until(() => axis.getAttribute('aria-valuetext') === 'Automatic fit', 'auto reset')
    if (firstBody().extent !== auto.extent || firstBody().y !== auto.y) throw Error('Auto reset did not restore geometry')

    await dragAxis(160, 220)
    await until(() => axis.getAttribute('aria-valuetext') !== 'Automatic fit', 'manual compress')
    if (!(Number(axis.getAttribute('aria-valuenow')) < 100)) throw Error('Drag down did not compress')
    if (firstBody().extent >= auto.extent) throw Error('Compression did not reduce candle extent')
    get('button[aria-label="Reset price scale to auto-fit"]').click()
    await until(() => axis.getAttribute('aria-valuetext') === 'Automatic fit', 'auto reset after compress')

    await dragAxis(160, 100)
    await until(() => axis.getAttribute('aria-valuenow') !== '100', 'manual scale before zoom')
    const manualNow = axis.getAttribute('aria-valuenow')
    const beforeZoomCount = rects()
    get('button[aria-label="Zoom in"]').click()
    await until(() => rects() !== beforeZoomCount, 'horizontal zoom with manual price scale')
    if (axis.getAttribute('aria-valuenow') !== manualNow) throw Error('Horizontal zoom reset manual price scale')
    get('button[aria-label="Reset price scale to auto-fit"]').click()
    await until(() => axis.getAttribute('aria-valuetext') === 'Automatic fit', 'auto reset before keyboard')

    await dragAxis(160, 100)
    await until(() => axis.getAttribute('aria-valuetext') !== 'Automatic fit', 'manual scale before keyboard')
    axis.focus()
    const beforeKey = axis.getAttribute('aria-valuenow')
    axis.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowUp', bubbles: true, cancelable: true }))
    await until(() => axis.getAttribute('aria-valuenow') !== beforeKey, 'keyboard price scale')
    axis.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }))
    await until(() => axis.getAttribute('aria-valuetext') === 'Automatic fit', 'keyboard reset')
    if (get('button[aria-label="Reset price scale to auto-fit"]').tabIndex !== 0) throw Error('Auto reset not keyboard focusable')

    const stretch = get('button[aria-label="Stretch price scale"]')
    const compress = get('button[aria-label="Compress price scale"]')
    const autoButton = get('button[aria-label="Reset price scale to auto-fit"]')
    if (autoButton.getAttribute('aria-pressed') !== 'true') throw Error('Auto not selected at auto-fit')
    const timeCount = rects()
    stretch.click()
    await until(() => axis.getAttribute('aria-valuenow') === '110', 'Stretch tap step')
    if (autoButton.getAttribute('aria-pressed') !== 'false') throw Error('Auto still selected while stretched')
    if (rects() !== timeCount) throw Error('Stretch tap changed time count')
    compress.click()
    await until(() => axis.getAttribute('aria-valuetext') === '100% of automatic fit', 'Compress tap step')
    if (rects() !== timeCount) throw Error('Compress tap changed time count')
    autoButton.click()
    await until(() => axis.getAttribute('aria-valuetext') === 'Automatic fit' && autoButton.getAttribute('aria-pressed') === 'true', 'Auto tap reset')
    for (let i = 0; i < 40 && !stretch.disabled; i++) { stretch.click(); await sleep(4) }
    await until(() => stretch.disabled && axis.getAttribute('aria-valuenow') === '800', 'Stretch limit disabled')
    if (rects() !== timeCount) throw Error('Stretch limit changed time count')
    autoButton.click()
    await until(() => axis.getAttribute('aria-valuetext') === 'Automatic fit', 'Auto reset after max')
    for (let i = 0; i < 40 && !compress.disabled; i++) { compress.click(); await sleep(4) }
    await until(() => compress.disabled && axis.getAttribute('aria-valuenow') === '25', 'Compress limit disabled')
    if (rects() !== timeCount) throw Error('Compress limit changed time count')
    autoButton.click()
    await until(() => axis.getAttribute('aria-valuetext') === 'Automatic fit', 'Auto reset after min')

    const beforePinch = rects()
    const touch = (type, id, x, y) => svg.dispatchEvent(new PointerEvent(type, {
      pointerId: id, pointerType: 'touch', isPrimary: id === 11, button: 0, buttons: type === 'pointerup' ? 0 : 1,
      clientX: x, clientY: y, bubbles: true, cancelable: true,
    }))
    touch('pointerdown', 11, 200, 180); touch('pointerdown', 12, 280, 180)
    touch('pointermove', 12, 380, 180)
    await until(() => rects() < beforePinch && rects() >= 12, 'touch pinch zoom')
    touch('pointerup', 11, 200, 180); touch('pointerup', 12, 380, 180)

    key('ArrowLeft', true)
    await sleep(20)
    const anchoredRead = read()
    if (!anchoredRead) throw Error('Missing anchored readout')
    const initialWidth = Number(firstBody().width)
    for (let step = 0; step < 12 && rects() < 900; step++) {
      const before = rects(), requests = historyRequests.length
      wheel(400)
      await until(() => rects() !== before || historyRequests.length !== requests || rects() >= 900, `deep zoom step ${step}`)
      await sleep(20)
      if (read() !== anchoredRead) throw Error(`Anchor moved while zooming/loading: ${read()}`)
    }
    await until(() => rects() >= 900 && historyRequests.length >= 4, 'deep synthetic pages')
    if (read() !== anchoredRead) throw Error('Anchor moved after loading older pages')
    if (historyRequests.some(url => !url.includes('limit=300'))) throw Error('Non-bounded older page request')
    if (!historyRequests.some(url => url.includes('before='))) throw Error('No cursor page requested')
    if (new Set(historyRequests).size !== historyRequests.length) throw Error('Duplicate cursor page requested')
    if (!(Number(firstBody().width) < initialWidth)) throw Error('More candles did not narrow candle spacing')
    document.body.dataset.result = 'pass'
    document.body.dataset.dense = String(rects())
    document.body.dataset.pages = String(historyRequests.length)
  } catch (error) { document.body.dataset.result = error.message }
}

async function anchoredRetryScenario() {
  const sleep = n => new Promise(resolve => setTimeout(resolve, n))
  async function until(fn, label = String(fn), tries = 240) {
    for (let i = 0; i < tries; i++) { if (fn()) return; await sleep(20) }
    throw Error(`Missing: ${label}`)
  }
  const get = selector => document.querySelector(selector)
  const read = () => get('.mc-readout')?.textContent ?? ''
  const button = text => [...document.querySelectorAll('button')].find(b => b.textContent === text && b.getBoundingClientRect().width)
  const rects = () => get('.mc-plot').querySelectorAll('rect[opacity=".5"]').length
  const key = (key, shiftKey = false) => get('.mc-plot').dispatchEvent(new KeyboardEvent('keydown', { key, shiftKey, bubbles: true }))
  const start = Date.parse('2026-01-01T00:00:00Z'), end = Date.parse('2026-03-01T00:00:00Z')
  const startText = new Date(start).toISOString(), endText = new Date(end).toISOString()
  const requests = []
  const make = (time, step) => {
    const idx = Math.round((time - start) / step)
    const close = 100 + (idx % 120) * 0.25 + Math.sin(idx) * 0.5
    const open = close + ((idx % 7) - 3) * 0.15
    return { startedAt: new Date(time).toISOString(), open, high: Math.max(open, close) + 0.4, low: Math.min(open, close) - 0.4, close, volume: 10 + idx % 50 }
  }
  window.failOlder = false
  window.fetch = async (url, opts) => {
    if (url.includes('/demo-candles?')) {
      const p = new URL(url, 'https://fixture.invalid').searchParams
      if (p.get('limit') !== '300') throw Error('Unbounded page')
      const step = Number(p.get('seconds')) * 1000
      const before = p.get('before')
      const top = Math.min(end, before ? Math.ceil(Date.parse(before) / step) * step : end)
      const bars = Array.from({ length: 300 }, (_, i) => make(top - (300 - i) * step, step))
        .filter(bar => Date.parse(bar.startedAt) >= start)
      requests.push(url)
      if (before && window.failOlder) return Response.json({ message: 'Offline fixture' }, { status: 503 })
      return Response.json({
        source: 'Synthetic demo history', version: 'fixture', startUtc: startText, endUtc: endText,
        listedAt: '2026-02-28T23:59:59Z', candles: bars,
        nextBefore: bars.length && Date.parse(bars[0].startedAt) > start ? bars[0].startedAt : null,
      })
    }
    if (opts?.method !== 'GET' || !url.startsWith('/api/market/stocks/2/candles?')) throw Error('Unexpected request')
    return Response.json([])
  }
  try {
    window.mountChart()
    await until(() => button('History'), 'History control')
    button('History').click(); await until(() => get('[role=switch]')); get('[role=switch]').click()
    await until(() => get('.mc-plot') && rects() === 72, 'synthetic chart')
    if (requests.length !== 1) throw Error(`Initially requested ${requests.length} history pages`)
    window.failOlder = true // Pan itself can now request history; arm before navigating.
    for (let i = 0; i < 40; i++) { key('ArrowLeft', true); await sleep(5) }
    // Cancel deferred pan before testing zoom-only retry anchoring.
    key('ArrowRight', true); await sleep(20)
    const anchoredRead = read()
    if (!anchoredRead || rects() !== 72) throw Error('Could not pan to the oldest full synthetic window')
    get('.mc-plot').dispatchEvent(new WheelEvent('wheel', { deltaY: 400, bubbles: true, cancelable: true }))
    await until(() => requests.length === 2, 'older history request while zoomed out')
    await until(() => get('.mc-warning') && button('Retry'), 'visible failed-history warning and Retry')
    if (rects() !== 72) throw Error(`Failed older load altered rows: ${rects()}`)
    if (read() !== anchoredRead) throw Error('Anchor moved when older load failed')
    const failedUrl = requests[1]
    await sleep(500)
    if (requests.length !== 2) throw Error(`Automatic retry storm issued ${requests.length} requests`)
    window.failOlder = false
    button('Retry').click()
    await until(() => requests.length === 3 && rects() > 72, 'explicit retry loads older history')
    if (requests[2] !== failedUrl) throw Error('Retry did not request the exact failed older cursor')
    if (read() !== anchoredRead) throw Error('Anchor moved after retry loaded older history')
    if (rects() <= 72) throw Error('Visible count did not grow after retry')
    await until(() => !get('.mc-warning'), 'warning cleared after retry')
    await until(() => document.querySelectorAll('.mc-price-series').length === 1, 'single price series')
    const rowsAfterRetry = rects()
    button('Stretch').click()
    await until(() => get('.mc-price-axis').getAttribute('aria-valuenow') !== '100', 'vertical tap during anchored view')
    if (read() !== anchoredRead || rects() !== rowsAfterRetry) throw Error('Vertical tap changed anchor or visible row count')
    button('Auto').click()
    await until(() => get('.mc-price-axis').getAttribute('aria-valuetext') === 'Automatic fit', 'auto reset during anchored view')
    document.body.dataset.result = 'pass'
    document.body.dataset.rows = String(rowsAfterRetry)
  } catch (error) { document.body.dataset.result = error.message }
}

async function liveDeepScenario() {
  const sleep = n => new Promise(resolve => setTimeout(resolve, n))
  async function until(fn, label = String(fn), tries = 260) {
    for (let i = 0; i < tries; i++) { if (fn()) return; await sleep(25) }
    throw Error(`Missing: ${label}`)
  }
  const get = selector => document.querySelector(selector)
  const read = () => get('.mc-readout')?.textContent ?? ''
  const button = text => [...document.querySelectorAll('button')].find(b => b.textContent === text && b.getBoundingClientRect().width)
  const rects = () => get('.mc-plot').querySelectorAll('rect[opacity=".5"]').length
  const key = (key, shiftKey = false) => get('.mc-plot').dispatchEvent(new KeyboardEvent('keydown', { key, shiftKey, bubbles: true }))
  const wheel = deltaY => get('.mc-plot').dispatchEvent(new WheelEvent('wheel', { deltaY, bubbles: true, cancelable: true }))
  const requests = [], demoRequests = []
  let deepSeen = false
  window.failDeep = false
  const make = (time, step) => {
    const idx = Math.round(time / step)
    const close = 100 + (idx % 97) * 0.5 + Math.sin(idx) * 0.4
    const open = close + ((idx % 7) - 3) * 0.2
    return { startedAt: new Date(time).toISOString(), open, high: Math.max(open, close) + 0.5, low: Math.min(open, close) - 0.5, close, volume: 10 + idx % 40 }
  }
  window.fetch = async (url, opts) => {
    const raw = String(url)
    if (raw.includes('/demo-candles?')) {
      demoRequests.push(raw)
      // A publication must actually cover its aligned 300-bar fixture.
      const now = Math.floor(Date.now() / 900000) * 900000
      return Response.json({
        source: 'Synthetic demo history', version: 'fixture',
        startUtc: new Date(now - 299 * 900000).toISOString(), endUtc: new Date(now + 900000).toISOString(),
        listedAt: new Date(now - 299 * 900000).toISOString(), nextBefore: null,
        candles: Array.from({ length: 300 }, (_, i) => make(now - (299 - i) * 900000, 900000)),
      })
    }
    if (!raw.includes('/candles?') || opts?.method !== 'GET') throw Error(`Unexpected request ${raw}`)
    const p = new URL(raw, 'https://fixture.invalid').searchParams
    const seconds = Number(p.get('seconds')), count = Number(p.get('count')), deep = p.get('deep') === 'true'
    if (count > 300 && !deep) throw Error('Deep count without deep flag')
    const request = { url: raw, seconds, count, deep, afterDeep: deepSeen }
    requests.push(request)
    if (count > 300) deepSeen = true
    if (deep && window.failDeep) return Response.json({ message: 'Offline fixture' }, { status: 503 })
    const step = seconds * 1000, nowBucket = Math.floor(Date.now() / step) * step
    const bars = Math.min(count, 900)
    return Response.json(Array.from({ length: bars }, (_, i) => make(nowBucket - (bars - 1 - i) * step, step)))
  }
  try {
    window.mountChart()
    await until(() => get('.mc-plot') && rects() === 72, 'live chart')
    await until(() => requests.length >= 1, 'initial live request')
    if (requests[0].count !== 300 || requests[0].deep) throw Error(`Initial live request was ${requests[0].url}`)
    for (let i = 0; i < 52; i++) { key('ArrowLeft', true); await sleep(5) }
    const anchoredRead = read()
    if (!anchoredRead || rects() !== 72) throw Error('Could not anchor at oldest live window')
    window.failDeep = true
    wheel(400)
    await until(() => requests.some(r => r.count === 600 && r.deep), 'progressive 600 request')
    await until(() => get('.mc-warning') && button('Retry'), 'live expansion warning and Retry')
    if (rects() !== 72) throw Error(`Failed deep expansion lost visible rows: ${rects()}`)
    if (read() !== anchoredRead) throw Error('Failed deep expansion moved the anchored viewport')
    if (requests.some(r => r.count > 600)) throw Error('Expansion skipped progressive budget')
    window.failDeep = false
    button('Retry').click()
    await until(() => rects() > 72 && !get('.mc-warning'), 'retry loaded deep live rows')
    if (read() !== anchoredRead) throw Error('Retry deep live expansion moved anchor')
    for (let i = 0; i < 6; i++) { wheel(400); await sleep(35) }
    await until(() => requests.some(r => r.count === 1200 && r.deep), 'ceiling 1200 request')
    await until(() => rects() > 300, 'more than 300 live rows rendered')
    if (read() !== anchoredRead) throw Error('Ceiling expansion moved anchored viewport')
    if (requests.some(r => r.count > 1200 || (r.count > 300 && !r.deep))) throw Error('Invalid deep live request')
    if (demoRequests.length) throw Error('Synthetic request during default live mode')
    for (let i = 0; i < 90; i++) { key('ArrowRight', true); await sleep(4) }
    const zoomOut = get('button[aria-label="Zoom out"]')
    for (let i = 0; i < 30 && !zoomOut.disabled; i++) { zoomOut.click(); await sleep(3) }
    await until(() => rects() === 900 && zoomOut.disabled, 'actual available rows at ceiling')
    await until(() => requests.some(r => r.afterDeep && r.count <= 3 && !r.deep), 'small live delta after expansion')
    if (demoRequests.length) throw Error('Synthetic request after live expansion')
    // Source toggle resets the budget for the new live session back to 300/default.
    button('History').click(); await until(() => get('[role=switch]')); get('[role=switch]').click()
    await until(() => demoRequests.length === 1 && get('.mc-plot'), 'synthetic source')
    get('[role=switch]').click()
    await until(() => { const last = requests.at(-1); return last && last.count === 300 && !last.deep }, 'live budget reset after source toggle')
    await until(() => get('.mc-plot') && requests.at(-1).seconds === 900, 'live source restored')
    // Interval change also resets to the default 300 subscription budget.
    button('30m').click()
    await until(() => { const last = requests.at(-1); return last && last.seconds === 1800 && last.count === 300 && !last.deep }, 'live budget reset after interval change')
    document.body.dataset.result = 'pass'
    document.body.dataset.rows = String(rects())
  } catch (error) { document.body.dataset.result = error.message }
}

async function liveBoundaryScenario(mode) {
  const sleep = n => new Promise(resolve => setTimeout(resolve, n))
  async function until(fn, label = String(fn), tries = 260) {
    for (let i = 0; i < tries; i++) { if (fn()) return; await sleep(25) }
    throw Error(`Missing: ${label}`)
  }
  const get = selector => document.querySelector(selector)
  const rects = () => get('.mc-plot')?.querySelectorAll('rect[opacity=".5"]').length ?? 0
  const requests = [], demoRequests = []
  const step = 900000, bucket = Math.floor(Date.now() / step) * step
  const make = offset => ({
    startedAt: new Date(bucket - offset * step).toISOString(),
    open: 100 + offset * 0.01, high: 101 + offset * 0.01, low: 99 + offset * 0.01,
    close: 100.2 + offset * 0.01, volume: 1,
  })
  const offsets = mode === 'empty'
    ? Array.from({ length: 80 }, (_, i) => 400 + i)
    : [...Array.from({ length: 10 }, (_, i) => i), ...Array.from({ length: 60 }, (_, i) => 400 + i), ...Array.from({ length: 400 }, (_, i) => 700 + i)]
  window.fetch = async url => {
    const raw = String(url)
    if (raw.includes('demo-candles')) { demoRequests.push(raw); throw Error('Synthetic forbidden') }
    const p = new URL(raw, 'https://fixture.invalid').searchParams
    const count = Number(p.get('count'))
    requests.push({ url: raw, count, deep: p.get('deep') === 'true' })
    return Response.json(offsets.filter(i => i < count).sort((a, b) => b - a).map(make))
  }
  try {
    window.mountChart()
    await until(() => requests.length >= 1 && (mode === 'empty'
      ? get('.mc-empty')?.textContent.includes('No candles for this interval.')
      : rects() === 10), 'initial live boundary window')
    await sleep(350)
    const initialRequests = requests.slice()
    if (initialRequests.some(request => request.count > 300 || request.deep)) {
      throw Error(`Live expanded before outward demand: ${initialRequests.map(request => request.url).join(' | ')}`)
    }
    if (demoRequests.length) throw Error('Synthetic requested in live mode')
    const zoomOut = get('button[aria-label="Zoom out"]')
    if (!zoomOut || zoomOut.disabled) throw Error('Zoom out unavailable for empty/sparse window')
    for (let i = 0; i < 14; i++) {
      const button = get('button[aria-label="Zoom out"]')
      if (button && !button.disabled) button.click()
      await sleep(30)
    }
    await until(() => rects() === (mode === 'empty' ? 80 : 470), `${mode} older executed rows`)
    await until(() => requests.some(request => request.count === 1200 && request.deep), `${mode} 1200 chain`)
    const deepOrder = requests.filter(request => request.deep).map(request => request.count)
    if (deepOrder[0] !== 600 || !deepOrder.includes(1200)) throw Error(`Non-progressive deep request order: ${deepOrder.join(',')}`)
    if (requests.some(request => request.count > 1200 || (request.count > 300 && !request.deep))) throw Error('Invalid live request budget or deep flag')
    if (requests.some(request => request.count === 900 || request.count === 1000)) throw Error('Skipped progressive budget step')
    if (demoRequests.length) throw Error('Synthetic requested while expanding actual live trades')
    if (!get('button[aria-label="Zoom out"]')?.disabled) throw Error('Zoom out should stop at actual available rows')
    document.body.dataset.result = 'pass'
    document.body.dataset.rows = String(rects())
    document.body.dataset.requests = requests.map(request => request.count + (request.deep ? 'd' : '')).join(',')
  } catch (error) { document.body.dataset.result = error.message }
}

async function touchFixture() {
  const sleep = n => new Promise(resolve => setTimeout(resolve, n))
  const until = async fn => { for (let i = 0; i < 240; i++) { if (fn()) return; await sleep(20) } throw Error('Missing touch chart') }
  const now = Date.now(), bucket = Math.floor(now / 900000) * 900000
  const candles = Array.from({ length: 100 }, (_, i) => ({
    startedAt: new Date(bucket - (99 - i) * 900000).toISOString(),
    open: i + 9, high: i + 12, low: i + 8, close: i + 10, volume: i + 1,
  }))
  window.fetch = async url => {
    if (String(url).includes('/candles?')) return Response.json(candles)
    throw Error(`Unexpected request ${url}`)
  }
  window.mountChart()
  await until(() => document.querySelector('.mc-plot')?.getBoundingClientRect().height > 100)
  await sleep(100)
  document.body.dataset.ready = '1'
}

async function runTouchScenario(dir, css) {
  const chromeBin = process.env.CHROME_BIN || 'chromium'
  const html = `<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><style>body{margin:0;font:14px system-ui}main{width:100%;height:600px}${css}</style><main></main><div style="height:1200px">Outside chart scrolling area</div><script src="/chart.js"></script><script>addEventListener('load',()=>(${touchFixture})())</script>`
  const server = createServer(async (req, res) => {
    if (req.url === '/chart.js') {
      res.setHeader('content-type', 'text/javascript')
      res.end(await readFile(join(dir, 'chart.js')))
    } else {
      res.setHeader('content-type', 'text/html')
      res.end(html)
    }
  }).listen(0, '127.0.0.1')
  await once(server, 'listening')
  const port = await new Promise((resolve, reject) => {
    const probe = createNetServer()
    probe.on('error', reject)
    probe.listen(0, '127.0.0.1', () => { const { port: value } = probe.address(); probe.close(() => resolve(value)) })
  })
  const profile = join(dir, 'profile-touch')
  const chrome = spawn(chromeBin, ['--headless', '--no-sandbox', '--disable-dev-shm-usage', '--disable-gpu', '--disable-background-networking',
    '--disable-background-timer-throttling', '--disable-renderer-backgrounding', '--disable-backgrounding-occluded-windows',
    `--remote-debugging-port=${port}`, '--remote-debugging-address=127.0.0.1', `--user-data-dir=${profile}`, 'about:blank'], { stdio: 'ignore' })
  let ws
  const sleep = n => new Promise(resolve => setTimeout(resolve, n))
  try {
    let target
    for (let i = 0; i < 120 && !target; i++) {
      try {
        const list = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json()
        target = list.find(item => item.type === 'page')
      } catch { /* Chrome is still starting */ }
      if (!target) await sleep(100)
    }
    assert.ok(target, 'touch Chrome debugging target')
    ws = new WebSocket(target.webSocketDebuggerUrl)
    await new Promise((resolve, reject) => { ws.addEventListener('open', resolve, { once: true }); ws.addEventListener('error', reject, { once: true }) })
    let id = 0
    const pending = new Map()
    ws.addEventListener('message', event => {
      const message = JSON.parse(event.data)
      if (!message.id) return
      const entry = pending.get(message.id)
      if (!entry) return
      pending.delete(message.id)
      if (message.error) entry.reject(new Error(message.error.message))
      else entry.resolve(message.result)
    })
    const send = (method, params = {}) => new Promise((resolve, reject) => {
      pending.set(++id, { resolve, reject })
      ws.send(JSON.stringify({ id, method, params }))
    })
    const evaluate = async expression => {
      const result = await send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true })
      if (result.exceptionDetails) throw Error(JSON.stringify(result.exceptionDetails))
      return result.result.value
    }
    const waitFor = async (expression, label) => {
      for (let i = 0; i < 200; i++) { if (await evaluate(expression)) return; await sleep(25) }
      throw Error(`Missing touch state: ${label}`)
    }
    await send('Page.enable'); await send('Runtime.enable')
    await send('Page.bringToFront')
    await send('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 1, mobile: false })
    await send('Page.navigate', { url: `http://127.0.0.1:${server.address().port}/` })
    await waitFor(`document.body?.dataset.ready === '1'`, 'chart ready')
    await send('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 1, mobile: true })
    await send('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 5 })
    await sleep(150)
    await evaluate(`window.__touchEvents=[];['pointerdown','pointermove','pointerup','pointercancel'].forEach(t=>document.addEventListener(t,e=>window.__touchEvents.push({type:t,trusted:e.isTrusted,pointerType:e.pointerType}),true))`)
    const state = () => evaluate(`(()=>{const a=document.querySelector('.mc-price-axis'),s=document.querySelector('.mc-plot');return {scale:Number(a.getAttribute('aria-valuenow')),text:a.getAttribute('aria-valuetext'),scroll:scrollY,rows:s.querySelectorAll('rect[opacity=".5"]').length}})()`)
    const reset = async () => {
      await evaluate(`document.querySelector('button[aria-label="Reset price scale to auto-fit"]').click()`)
      await waitFor(`document.querySelector('.mc-price-axis').getAttribute('aria-valuetext') === 'Automatic fit'`, 'auto reset')
    }
    const touch = (type, points) => send('Input.dispatchTouchEvent', {
      type, touchPoints: points.map(([pid, x, y]) => ({ id: pid, x, y, radiusX: 2, radiusY: 2, force: 1 })),
    })
    const gesture = async (pid, x, y, distance, steps = 8) => {
      await touch('touchStart', [[pid, x, y]])
      for (let i = 1; i <= steps; i++) { await touch('touchMove', [[pid, x, y - distance * i / steps]]); await sleep(20) }
      await touch('touchEnd', [])
      await sleep(120)
    }
    const axis = await evaluate(`(()=>{const r=document.querySelector('.mc-price-axis').getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height*0.6,height:r.height,bottom:r.bottom}})()`)
    const before = await state()
    await gesture(1, axis.x, axis.y, 96)
    const after = await state()
    const events = await evaluate('window.__touchEvents')
    const cancelCount = events.filter(event => event.type === 'pointercancel').length
    assert.ok(after.scale > 140, `trusted touch axis stretch too small: ${after.scale}% (expected full ~162%)`)
    assert.equal(after.scroll, before.scroll, `trusted touch axis gesture scrolled page to ${after.scroll}`)
    assert.equal(after.rows, before.rows, 'axis touch changed time count')
    assert.equal(cancelCount, 0, `trusted axis gesture was cancelled ${cancelCount} time(s)`)
    assert.ok(events.some(event => event.type === 'pointerup' && event.trusted), 'trusted pointerup received')

    await reset()
    await touch('touchStart', [[2, axis.x, axis.y]])
    await touch('touchMove', [[2, axis.x, axis.y - 24]])
    await sleep(30)
    await touch('touchCancel', [])
    await sleep(80)
    await reset()
    const afterCancelScroll = await state()
    await gesture(3, axis.x, axis.y, 60)
    const fresh = await state()
    assert.ok(fresh.scale > 120, `fresh axis gesture after cancel failed: ${fresh.scale}%`)
    assert.equal(fresh.scroll, afterCancelScroll.scroll, 'fresh axis gesture scrolled page')

    await reset()
    const beforeDown = await state()
    await gesture(6, axis.x, axis.y, -60)
    const down = await state()
    assert.ok(down.scale < 85, `trusted touch axis compression too small: ${down.scale}%`)
    assert.equal(down.scroll, beforeDown.scroll, 'downward axis gesture scrolled page')
    assert.equal(down.rows, beforeDown.rows, 'downward axis gesture changed time count')

    await reset()
    await evaluate('window.scrollTo(0,0)')
    await sleep(40)
    await gesture(4, 120, 760, 220)
    const bodyScroll = await evaluate('scrollY')
    assert.ok(bodyScroll > 50, `ordinary body touch scrolling failed: ${bodyScroll}`)
    await evaluate('window.scrollTo(0,0)')
    await sleep(40)
    const plot = await evaluate(`(()=>{const r=document.querySelector('.mc-plot').getBoundingClientRect();return {x:r.x+r.width*0.35,y:r.y+r.height*0.7}})()`)
    await gesture(5, plot.x, plot.y, 140)
    const chartScroll = await evaluate('scrollY')
    assert.ok(chartScroll > 20, `ordinary chart-area touch scrolling failed: ${chartScroll}`)
    await evaluate(`document.querySelector('.mc-plot').dispatchEvent(new WheelEvent('wheel',{deltaY:40,bubbles:true,cancelable:true}))`)
    return { before, after, down, fresh, bodyScroll, chartScroll, axis, events: events.length }
  } finally {
    try { ws?.close() } catch { /* already closed */ }
    chrome.kill()
    server.close()
  }
}

const root = fileURLToPath(new URL('../', import.meta.url))
const entry = fileURLToPath(new URL('./chart-interaction-entry.mjs', import.meta.url))
const result = await build({ root, configFile: false, logLevel: 'error', define: { 'process.env.NODE_ENV': '"production"' }, build: { write: false, lib: { entry, name: 'ChartInteractionTest', formats: ['iife'] } } })
const { output } = Array.isArray(result) ? result[0] : result
const dir = await mkdtemp(join(tmpdir(), 'stock-chart-interaction-'))
try {
  await writeFile(join(dir, 'chart.js'), output.find(f => f.type === 'chunk').code)
  const css = output.find(f => f.fileName.endsWith('.css')).source
  const file = join(dir, 'desktop.html')
  await writeFile(file, `<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width"><style>body{margin:0;font:14px system-ui}main{width:780px;height:480px}${css}</style><main></main><script src="chart.js"></script><script>(${scenario})()</script>`)
  const { stdout } = await promisify(execFile)(process.env.CHROME_BIN || 'chromium', [
    '--headless', '--no-sandbox', '--disable-dev-shm-usage', '--disable-gpu', '--disable-background-networking',
    `--user-data-dir=${dir}/profile`, '--window-size=780,480', '--virtual-time-budget=35000', '--dump-dom', pathToFileURL(file).href,
  ], { maxBuffer: 2e6, timeout: 90000 })
  const status = stdout.match(/<body[^>]*data-result="([^"]*)"/)?.[1]
  assert.equal(status, 'pass', `interactions: ${stdout.match(/<body[^>]*>/)?.[0] ?? stdout.slice(0, 400)}`)
  console.log(`desktop: smooth wheel/ctrl-key zoom, pinch, deeper synthetic history (${stdout.match(/data-dense="([\d]+)"/)?.[1]} candles / ${stdout.match(/data-pages="([\d]+)"/)?.[1]} pages), anchored history load, price-axis drag/keyboard reset passed`)

  const anchoredFile = join(dir, 'anchored.html')
  await writeFile(anchoredFile, `<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width"><style>body{margin:0;font:14px system-ui}main{width:780px;height:480px}${css}</style><main></main><script src="chart.js"></script><script>(${anchoredRetryScenario})()</script>`)
  const anchored = await promisify(execFile)(process.env.CHROME_BIN || 'chromium', [
    '--headless', '--no-sandbox', '--disable-dev-shm-usage', '--disable-gpu', '--disable-background-networking',
    `--user-data-dir=${dir}/profile-anchored`, '--window-size=780,480', '--virtual-time-budget=35000', '--dump-dom', pathToFileURL(anchoredFile).href,
  ], { maxBuffer: 2e6, timeout: 90000 })
  const anchoredStatus = anchored.stdout.match(/<body[^>]*data-result="([^"]*)"/)?.[1]
  assert.equal(anchoredStatus, 'pass', `anchored history: ${anchored.stdout.match(/<body[^>]*>/)?.[0] ?? anchored.stdout.slice(0, 400)}`)
  console.log(`anchored: oldest-window zoom requested preceding history, failed older load warned without retry storm, explicit Retry reloaded exact cursor (${anchored.stdout.match(/data-rows="([\d]+)"/)?.[1]} rows) with right edge fixed`)

  const liveFile = join(dir, 'live.html')
  await writeFile(liveFile, `<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width"><style>body{margin:0;font:14px system-ui}main{width:780px;height:480px}${css}</style><main></main><script src="chart.js"></script><script>(${liveDeepScenario})()</script>`)
  const live = await promisify(execFile)(process.env.CHROME_BIN || 'chromium', [
    '--headless', '--no-sandbox', '--disable-dev-shm-usage', '--disable-gpu', '--disable-background-networking',
    `--user-data-dir=${dir}/profile-live`, '--window-size=780,480', '--virtual-time-budget=45000', '--dump-dom', pathToFileURL(liveFile).href,
  ], { maxBuffer: 2e6, timeout: 120000 })
  const liveStatus = live.stdout.match(/<body[^>]*data-result="([^"]*)"/)?.[1]
  assert.equal(liveStatus, 'pass', `live deep history: ${live.stdout.match(/<body[^>]*>/)?.[0] ?? live.stdout.slice(0, 400)}`)
  console.log(`live: default 300 → 600 → 1200 progressive deep polling, failure retry, anchored viewport, 900 actual rows, source/interval budget reset passed`)

  for (const mode of ['empty', 'sparse']) {
    const boundaryFile = join(dir, `boundary-${mode}.html`)
    await writeFile(boundaryFile, `<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width"><style>body{margin:0;font:14px system-ui}main{width:780px;height:480px}${css}</style><main></main><script src="chart.js"></script><script>(${liveBoundaryScenario})(${JSON.stringify(mode)})</script>`)
    const boundary = await promisify(execFile)(process.env.CHROME_BIN || 'chromium', [
      '--headless', '--no-sandbox', '--disable-dev-shm-usage', '--disable-gpu', '--disable-background-networking',
      `--user-data-dir=${dir}/profile-boundary-${mode}`, '--window-size=780,480', '--virtual-time-budget=45000', '--dump-dom', pathToFileURL(boundaryFile).href,
    ], { maxBuffer: 2e6, timeout: 120000 })
    const boundaryStatus = boundary.stdout.match(/<body[^>]*data-result="([^"]*)"/)?.[1]
    assert.equal(boundaryStatus, 'pass', `live boundary ${mode}: ${boundary.stdout.match(/<body[^>]*>/)?.[0] ?? boundary.stdout.slice(0, 400)}`)
    console.log(`live ${mode}: no pre-demand expansion, outward zoom discovered ${boundary.stdout.match(/data-rows="([\d]+)"/)?.[1]} executed rows via [${boundary.stdout.match(/data-requests="([^"]+)"/)?.[1]}] passed`)
  }

  const touch = await runTouchScenario(dir, css)
  console.log(`trusted touch: mobile axis drag ${touch.before.scale}%→${touch.after.scale}% (down →${touch.down.scale}%) with scroll ${touch.after.scroll}; cancel recovery →${touch.fresh.scale}%; body/chart page scroll ${touch.bodyScroll}/${touch.chartScroll}px passed`)
} finally {
  await rm(dir, { recursive: true, force: true, maxRetries: 5 })
}
