// Run with CHROME_BIN. Uses the candidate's isolated Vite dev server and in-memory HTTP fixtures only.
import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { readFile, mkdtemp, rm } from 'node:fs/promises'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { createServer } from 'vite'

const root = fileURLToPath(new URL('../', import.meta.url))
const scratch = process.env.HERMES_SCRATCH || '/home/ubuntu/.hermes/profiles/developer/cache/scratch'
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms))
const tradeAt = Date.parse('2026-09-18T06:21:12.000Z')
const chartIntervals = [['1m', 60], ['5m', 300], ['15m', 900], ['30m', 1800], ['1H', 3600], ['4H', 14400], ['1D', 86400]]
const dailyCandles = [
  { startedAt: '2026-12-18T00:00:00Z', open: 247.07, high: 307.16, low: 204.69, close: 211.63, volume: 35492 },
  { startedAt: '2026-12-19T00:00:00Z', open: 213, high: 220.07, low: 113.75, close: 124.79, volume: 111197 },
  { startedAt: '2026-12-20T00:00:00Z', open: 125.33, high: 169.61, low: 65.19, close: 155.24, volume: 116568 },
  { startedAt: '2026-12-21T00:00:00Z', open: 156.2, high: 224.59, low: 91.82, close: 99.06, volume: 107510 },
  { startedAt: '2026-12-22T00:00:00Z', open: 98.46, high: 116.64, low: 64.89, close: 87.74, volume: 32424 },
]
const fixture = `(() => {
  const user = { id: 1, fullName: 'Executed History Fixture', email: 'fixture@example.invalid', role: 'Investor', walletBalance: 1000 }
  localStorage.setItem('stock_playground_token', 'isolated-executed-history-fixture')
  localStorage.setItem('stock_playground_user', JSON.stringify(user))
  const stock = { id: 1, symbol: 'NHPC', companyName: 'Nepal Hydro Power', previousClose: 99.06, currentPrice: 84.98, changePercent: -14.21, dayHigh: 116.64, dayLow: 64.89, volumeToday: 34255 }
  const tradeAt = ${tradeAt}
  const apiTime = value => new Date(value).toISOString().replace('.000Z', 'Z')
  const dailyCandles = ${JSON.stringify(dailyCandles)}
  Date.now = () => Date.parse('2026-12-22T12:00:00.000Z')
  window.__historyFixture = { ranges: [], live: [], demo: [], writes: [], failNextRange: false, dailyActual: false }
  window.fetch = async (input, options = {}) => {
    const url = new URL(input, location.href), path = url.pathname.replace(/^\\/api/, '')
    if (options.method && options.method !== 'GET') { __historyFixture.writes.push(String(input)); throw Error('Fixture blocks writes') }
    if (path.endsWith('/demo-candles')) { __historyFixture.demo.push(String(input)); return Response.json([]) }
    if (path.endsWith('/candle-history')) {
      const seconds = Number(url.searchParams.get('seconds')), count = Number(url.searchParams.get('count')), before = url.searchParams.get('before')
      const step = seconds * 1000, end = Date.parse(before), start = end - count * step, bucket = Math.floor(tradeAt / step) * step
      const actualDaily = seconds === 86400 && __historyFixture.dailyActual
      const candles = actualDaily
        ? dailyCandles.filter(candle => Date.parse(candle.startedAt) >= start && Date.parse(candle.startedAt) < end)
        : bucket >= start && bucket < end ? [{ startedAt: apiTime(bucket), open: 181700, high: 181800, low: 181650, close: 181734.29, volume: 1 }] : []
      const previousTradeBucketUtc = actualDaily ? null : tradeAt < start ? apiTime(bucket) : null
      __historyFixture.ranges.push({ seconds, count, before, start: new Date(start).toISOString(), candles: candles.length, previousTradeBucketUtc })
      if (__historyFixture.failNextRange) {
        __historyFixture.failNextRange = false
        return Response.json({ message: 'Fixture history unavailable' }, { status: 503 })
      }
      return Response.json({ startUtc: apiTime(start), endUtc: apiTime(end), candles, previousTradeBucketUtc })
    }
    if (path.endsWith('/candles')) {
      __historyFixture.live.push(String(input))
      const seconds = Number(url.searchParams.get('seconds'))
      return Response.json(seconds === 86400 && __historyFixture.dailyActual ? dailyCandles : [])
    }
    const data = {
      '/market/stocks': [stock], '/auth/me': user, '/market/settings': { code: 'NPR', symbol: 'Rs.' },
      '/investor/orders/open': [], '/investor/orders': [], '/investor/trades': [],
      '/investor/portfolio': { holdings: [] }, '/investor/wallet': { balance: 1000 },
      '/market/stocks/1/orderbook': { stockId: 1, symbol: 'NHPC', currentPrice: 84.98, buys: [], sells: [] },
      '/market/news': [],
    }[path]
    return Response.json(data ?? null, { status: data == null ? 404 : 200 })
  }
})()`

const server = await createServer({ root, server: { host: '127.0.0.1', port: 0, strictPort: false } })
await server.listen()
const profile = await mkdtemp(join(scratch, 'executed-history-chrome-'))
const chrome = spawn(process.env.CHROME_BIN || 'chromium', [
  '--headless', '--no-sandbox', '--disable-dev-shm-usage', '--disable-gpu', '--disable-background-networking',
  '--window-size=1600,1200', '--remote-debugging-port=0', `--user-data-dir=${profile}`, 'about:blank',
], { stdio: 'ignore' })
let ws
try {
  let target
  for (let i = 0; i < 100 && !target; i++) {
    try {
      const port = (await readFile(join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0]
      target = (await (await fetch(`http://127.0.0.1:${port}/json/list`)).json()).find(x => x.type === 'page')
    } catch { /* Chrome is starting. */ }
    if (!target) await sleep(50)
  }
  assert.ok(target, 'Chrome CDP page target')
  ws = new WebSocket(target.webSocketDebuggerUrl)
  await once(ws, 'open')
  let id = 0
  const pending = new Map()
  ws.addEventListener('message', event => {
    const message = JSON.parse(event.data), item = pending.get(message.id)
    if (!item) return
    pending.delete(message.id)
    if (message.error) item.reject(Error(message.error.message))
    else item.resolve(message.result)
  })
  const send = (method, params = {}) => new Promise((resolve, reject) => {
    const requestId = ++id
    pending.set(requestId, { resolve, reject })
    ws.send(JSON.stringify({ id: requestId, method, params }))
  })
  const evaluate = async expression => {
    const result = await send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true })
    if (result.exceptionDetails) throw Error(JSON.stringify(result.exceptionDetails))
    return result.result.value
  }
  const until = async (expression, label) => {
    for (let i = 0; i < 200; i++) {
      if (await evaluate(expression)) return
      await sleep(25)
    }
    throw Error(`Timed out: ${label}; ${JSON.stringify(await evaluate(`({ ranges: window.__historyFixture?.ranges, url: location.href, body: document.body.innerText.slice(0, 1000) })`))}`)
  }
  const click = text => evaluate(`[...document.querySelectorAll('button')].find(button => button.textContent.trim() === ${JSON.stringify(text)})?.click()`)
  const key = async (key, code, virtualKey, modifiers = 0) => {
    await send('Input.dispatchKeyEvent', { type: 'rawKeyDown', key, code, windowsVirtualKeyCode: virtualKey, nativeVirtualKeyCode: virtualKey, modifiers })
    await send('Input.dispatchKeyEvent', { type: 'keyUp', key, code, windowsVirtualKeyCode: virtualKey, nativeVirtualKeyCode: virtualKey, modifiers })
  }

  await send('Page.enable')
  await send('Page.addScriptToEvaluateOnNewDocument', { source: fixture })
  await send('Page.navigate', { url: `http://127.0.0.1:${server.httpServer.address().port}/investor/market` })
  await until(`document.querySelector('.market-chart h2')?.textContent === 'Nepal Hydro Power' && !!document.querySelector('.mc-plot')`, 'NHPC chart and mounted plot')

  const dailyStart = await evaluate(`__historyFixture.ranges.length`)
  await evaluate(`__historyFixture.dailyActual = true`)
  await click('1D')
  await until(`__historyFixture.ranges.slice(${dailyStart}).some(range => range.seconds === 86400) && __historyFixture.live.some(url => new URL(url, location.href).searchParams.get('seconds') === '86400')`, 'NHPC-format daily live and history fixture requests')
  await until(`!!document.querySelector('.mc-plot') && !document.querySelector('.mc-plot-empty')`, 'daily fixture loaded into the plot')
  const dailyMarks = await evaluate(`document.querySelectorAll('.mc-price-series > g').length`)
  assert.equal(dailyMarks, 5, 'Dec 18–22 daily candles with API Z timestamps match the .000Z viewport slots')
  assert.equal(await evaluate(`document.querySelectorAll('.mc-volume rect').length`), 5, 'history/live duplicate buckets render once each')
  assert.equal(await evaluate(`document.querySelectorAll('.mc-price-axis[role="slider"]').length`), 1, 'daily price axis uses matched candles')
  const hoverDailySlot = async utc => {
    const point = await evaluate(`(() => {
      const svg = document.querySelector('.mc-plot'), axis = document.querySelector('.mc-price-axis')
      const rect = svg.getBoundingClientRect(), viewWidth = svg.viewBox.baseVal.width
      const right = (axis.getBoundingClientRect().left - rect.left) * viewWidth / rect.width
      const index = (Date.parse(${JSON.stringify(utc)}) - Date.parse('2026-10-12T00:00:00Z')) / 86400000
      const x = 3 + (right - 6) / 72 * (index + 0.5)
      const point = { x: rect.left + x * rect.width / viewWidth, y: rect.top + rect.height / 2 }
      return point
    })()`)
    await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: point.x, y: point.y })
    await sleep(20)
    return evaluate(`document.querySelector('.mc-readout').innerText`)
  }
  const novemberHover = await hoverDailySlot('2026-11-18T00:00:00Z')
  const dec20Hover = await hoverDailySlot('2026-12-20T00:00:00Z')
  assert.ok(novemberHover.includes('18 Nov 2026') && novemberHover.includes('O —') && novemberHover.includes('C —') && novemberHover.includes('V —'), `November gap remains a null slot on the Dec 18–22 daily view: ${JSON.stringify(novemberHover)}`)
  assert.ok(dec20Hover.includes('20 Dec 2026') && dec20Hover.includes('O 125.33') && dec20Hover.includes('C 155.24'), `hover over a Dec 20 daily candle reports its actual OHLC: ${JSON.stringify(dec20Hover)}`)
  await evaluate(`__historyFixture.dailyActual = false`)

  for (const [label, seconds] of chartIntervals) {
    const intervalStart = await evaluate(`__historyFixture.ranges.length`)
    await click(label)
    await until(`__historyFixture.ranges.slice(${intervalStart}).some(range => range.seconds === ${seconds})`, `${label} initial history request`)
    await until(`!!document.querySelector('.mc-plot-empty')`, `${label} empty executed overlay`)
    const initialRange = await evaluate(`__historyFixture.ranges.slice(${intervalStart}).find(range => range.seconds === ${seconds})`)
    const step = seconds * 1000
    const tradeBucket = new Date(Math.floor(tradeAt / step) * step).toISOString()
    const jumpBefore = new Date(Math.floor(tradeAt / step) * step + step).toISOString()
    assert.equal(initialRange.count, 71, `${label} uses the default 72-slot viewport with its live boundary excluded`)
    assert.equal(initialRange.candles, 0, `${label} recent range contains no executed trade`)
    assert.ok(Date.parse(initialRange.start) > tradeAt, `${label} older execution is beyond the whole recent range`)
    assert.equal(Date.parse(initialRange.previousTradeBucketUtc), Date.parse(tradeBucket), `${label} range exposes the exact older execution bucket`)
    assert.ok((await evaluate(`document.querySelector('.mc-plot-empty').innerText`)).includes('No executed trades in this time range.'), `${label} distinguishes empty range`)
    assert.match(await evaluate(`document.querySelector('.mc-plot-empty').innerText`), /Show earlier trades/)
    assert.equal(await evaluate(`document.querySelectorAll('.mc-plot').length`), 1, `${label} empty plot remains mounted`)
    const emptySvg = await evaluate(`document.querySelector('.mc-plot').outerHTML`)
    assert.doesNotMatch(emptySvg, /NaN|Infinity/, `${label} empty axes do not use undefined candle values`)
    assert.ok((emptySvg.match(/<text/g) || []).length >= 5, `${label} empty time-axis slots remain visible`)

    await evaluate(`document.querySelector('.mc-plot').focus()`)
    const panStart = await evaluate(`__historyFixture.ranges.length`)
    await key('ArrowLeft', 'ArrowLeft', 37, 8)
    await until(`__historyFixture.ranges.slice(${panStart}).some(range => range.seconds === ${seconds} && Date.parse(range.before) < Date.parse(${JSON.stringify(initialRange.before)}))`, `${label} keyboard pan across empty time`)
    const pannedRange = await evaluate(`__historyFixture.ranges.slice(${panStart}).find(range => range.seconds === ${seconds} && Date.parse(range.before) < Date.parse(${JSON.stringify(initialRange.before)}))`)
    assert.equal(pannedRange.candles, 0, `${label} panned range is still empty`)
    assert.equal(Date.parse(pannedRange.previousTradeBucketUtc), Date.parse(tradeBucket), `${label} panning preserves predecessor cursor`)

    if (label === '1m') {
      const touchBox = await evaluate(`document.querySelector('.mc-plot').getBoundingClientRect().toJSON()`)
      const beforeTouch = pannedRange.before
      const touchStart = { x: touchBox.x + touchBox.width * 0.8, y: touchBox.y + touchBox.height * 0.5 }
      const touchMove = { x: touchStart.x + touchBox.width / 7, y: touchStart.y }
      const touchPointer = (type, point) => evaluate(`document.querySelector('.mc-plot').dispatchEvent(new PointerEvent(${JSON.stringify(type)}, ${JSON.stringify({
        bubbles: true, pointerId: 1, pointerType: 'touch', button: 0, clientX: point.x, clientY: point.y,
      })}))`)
      const touchStartIndex = await evaluate(`__historyFixture.ranges.length`)
      await touchPointer('pointerdown', touchStart)
      await touchPointer('pointermove', touchMove)
      await touchPointer('pointerup', touchMove)
      await until(`__historyFixture.ranges.slice(${touchStartIndex}).some(range => range.seconds === 60 && Date.parse(range.before) < Date.parse(${JSON.stringify(beforeTouch)}))`, '1m touch pan across empty time')
      assert.equal(await evaluate(`document.querySelectorAll('.mc-plot').length`), 1, '1m touch pan keeps the plot mounted')
    }

    const zoomStart = await evaluate(`__historyFixture.ranges.length`)
    const wheelPrevented = await evaluate(`(() => { const event = new WheelEvent('wheel', { bubbles: true, cancelable: true, deltaY: 120 }); document.querySelector('.mc-plot').dispatchEvent(event); return event.defaultPrevented })()`)
    assert.equal(wheelPrevented, true, `${label} plot captures wheel zoom inside the empty viewport`)
    await until(`__historyFixture.ranges.slice(${zoomStart}).some(range => range.seconds === ${seconds} && range.count > ${pannedRange.count})`, `${label} wheel zoom across empty time`)
    const zoomedRange = await evaluate(`__historyFixture.ranges.slice(${zoomStart}).find(range => range.seconds === ${seconds} && range.count > ${pannedRange.count})`)
    assert.equal(zoomedRange.candles, 0, `${label} zoomed range is still empty`)
    assert.equal(Date.parse(zoomedRange.previousTradeBucketUtc), Date.parse(tradeBucket), `${label} zoom preserves predecessor cursor`)
    assert.ok(Date.parse(zoomedRange.start) > tradeAt, `${label} zoomed viewport still leaves the older execution beyond its window`)
    assert.equal(await evaluate(`document.querySelectorAll('.mc-plot').length`), 1, `${label} zoom keeps the plot mounted`)

    const jumpStart = await evaluate(`__historyFixture.ranges.length`)
    await click('Show earlier trades')
    await until(`__historyFixture.ranges.slice(${jumpStart}).some(range => range.seconds === ${seconds} && range.before === ${JSON.stringify(jumpBefore)} && range.candles === 1)`, `${label} single predecessor jump`)
    await until(`document.activeElement?.classList.contains('mc-plot')`, `${label} focus returns to plot after predecessor jump`)
    const jumpedRange = await evaluate(`__historyFixture.ranges.slice(${jumpStart}).find(range => range.seconds === ${seconds} && range.before === ${JSON.stringify(jumpBefore)} && range.candles === 1)`)
    assert.equal(jumpedRange.previousTradeBucketUtc, null, `${label} jump lands on the oldest available execution`)
    assert.equal(await evaluate(`document.querySelectorAll('.mc-plot-empty').length`), 0, `${label} prior trade removes the empty overlay`)
    assert.equal(await evaluate(`document.querySelectorAll('.mc-price-series > g').length`), 1, `${label} prior trade timestamp matches its candle slot`)
    assert.equal(await evaluate(`document.querySelectorAll('.mc-price-axis[role="slider"]').length`), 1, `${label} price-scale slider remains available`)
    assert.match(await evaluate(`document.querySelector('.mc-history-caption').innerText`), /NPT.*Back to live/s, `${label} history caption uses NPT and offers live return`)
    assert.ok((await evaluate(`document.querySelector('.mc-readout').innerText`)).includes('181734.29'), `${label} readout uses actual earlier trade`)
    const afterJump = await evaluate(`__historyFixture.ranges.length`)
    await sleep(120)
    assert.equal(await evaluate(`__historyFixture.ranges.length`), afterJump, `${label} predecessor action does not scan repeatedly`)

    const liveStart = await evaluate(`__historyFixture.ranges.length`)
    await click('Back to live')
    const liveBefore = new Date(Math.floor(Date.parse('2026-12-22T12:00:00.000Z') / step) * step).toISOString()
    await until(`__historyFixture.ranges.slice(${liveStart}).some(range => range.seconds === ${seconds} && range.before === ${JSON.stringify(liveBefore)})`, `${label} back to live range`)
    await until(`!!document.querySelector('.mc-plot-empty')`, `${label} back to live empty range`)
    assert.equal(await evaluate(`document.querySelectorAll('.mc-history-caption').length`), 0, `${label} live view removes historical caption`)
  }

  assert.deepEqual(await evaluate(`({ demo: __historyFixture.demo, writes: __historyFixture.writes })`), { demo: [], writes: [] })
  await evaluate(`window.__historyFixture.failNextRange = true`)
  const retryStart = await evaluate(`__historyFixture.ranges.length`)
  await click('5m')
  await until(`__historyFixture.ranges.slice(${retryStart}).some(range => range.seconds === 300)`, '5m failed history request')
  await until(`!!document.querySelector('[aria-label="Retry loading executed candle history"]')`, 'visible history failure and retry action')
  assert.equal(await evaluate(`document.querySelectorAll('.mc-plot').length`), 1, 'plot remains mounted when history fails')
  assert.ok((await evaluate(`document.querySelector('.mc-plot-empty').innerText`)).includes('Could not load executed trades'))
  assert.ok(!(await evaluate(`document.querySelector('.mc-plot-empty').innerText`)).includes('No executed trades'))
  await evaluate(`document.querySelector('[aria-label="Retry loading executed candle history"]').click()`)
  await until(`__historyFixture.ranges.slice(${retryStart}).filter(range => range.seconds === 300).length >= 2 && !!document.querySelector('.mc-plot-empty')`, 'retry recovers the five-minute empty range')
  assert.ok((await evaluate(`document.querySelector('.mc-plot-empty').innerText`)).includes('No executed trades in this time range.'))
  const fiveMinuteJumpBefore = new Date(Math.floor(tradeAt / 300_000) * 300_000 + 300_000).toISOString()
  const retryJumpStart = await evaluate(`__historyFixture.ranges.length`)
  await click('Show earlier trades')
  await until(`__historyFixture.ranges.slice(${retryJumpStart}).some(range => range.seconds === 300 && range.before === ${JSON.stringify(fiveMinuteJumpBefore)} && range.candles === 1)`, '5m predecessor jump after retry')
  await click('Back to live')
  await until(`!!document.querySelector('.mc-plot-empty')`, '5m back to live after retry')
  assert.deepEqual(await evaluate(`({ demo: __historyFixture.demo, writes: __historyFixture.writes })`), { demo: [], writes: [] })
  console.log('PASS: all seven chart intervals, empty ranges beyond the 1D window, keyboard/touch/wheel navigation, exact one-step jumps, back-to-live, retry, and no synthetic requests or writes')
} finally {
  ws?.close()
  chrome.kill()
  await server.close()
  await once(chrome, 'close')
  await rm(profile, { recursive: true, force: true, maxRetries: 5 })
}
