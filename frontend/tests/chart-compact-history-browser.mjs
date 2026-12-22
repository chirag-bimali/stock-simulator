// Run after npm run build with CHROME_BIN. Real full Market, local read-only fixtures.
import assert from 'node:assert/strict'
import { createServer } from 'node:http'
import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { readFile, writeFile, mkdir, mkdtemp, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'

const dist = process.env.LAYOUT_DIST || fileURLToPath(new URL('../dist/', import.meta.url))
const out = process.env.LAYOUT_EVIDENCE || await mkdtemp(join(tmpdir(), 'chart-layout-evidence-'))
await mkdir(out, { recursive: true })
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms))
function fixture() {
  const user = { id: 1, fullName: 'Layout Fixture', email: 'fixture@example.invalid', role: 'Investor', walletBalance: 1000 }
  localStorage.setItem('stock_playground_token', 'isolated-layout-fixture')
  localStorage.setItem('stock_playground_user', JSON.stringify(user))
  const stock = { id: 1, symbol: 'TEST', companyName: 'QA Synthetic Fixture', previousClose: 99, currentPrice: 100, changePercent: 1, dayHigh: 102, dayLow: 98, volumeToday: 2 }
  const step = 900000, entry = Date.parse('2026-01-02T18:15:00Z'), start = entry - 1000 * step, end = entry + 1000 * step
  window.layout = { mode: 'ok', requests: [], errors: [], keys: [], writes: [] }
  addEventListener('error', e => layout.errors.push(e.message))
  addEventListener('unhandledrejection', e => layout.errors.push(String(e.reason)))
  addEventListener('keydown', e => { const event = { key: e.key, trusted: e.isTrusted }; layout.keys.push(event); queueMicrotask(() => { event.prevented = e.defaultPrevented; event.active = navigator.userActivation.isActive; event.focus = document.activeElement?.outerHTML }) }, true)
  addEventListener('cancel', e => layout.keys.push({ cancel: true, trusted: e.isTrusted }), true)
  window.fetch = async (url, options = {}) => {
    const u = new URL(url, location.href), p = u.pathname.replace(/^\/api/, '')
    if (options.method && options.method !== 'GET') { layout.writes.push(String(url)); throw Error('Fixture blocks writes') }
    if (p.endsWith('/demo-candles')) {
      layout.requests.push(String(url))
      const top = Math.min(end, u.searchParams.has('before') ? Date.parse(u.searchParams.get('before')) : end)
      // Oscillation makes candles and all studies visually meaningful, volume encodes the anchor.
      const candles = Array.from({ length: 300 }, (_, i) => {
        const at = top - (300 - i) * step, n = (at - start) / step + 1
        const open = 100 + Math.sin(n / 6) * 8, close = open + Math.cos(n / 3) * 2
        return { startedAt: new Date(at).toISOString(), open, close, high: Math.max(open, close) + 1, low: Math.min(open, close) - 1, volume: n }
      }).filter(c => Date.parse(c.startedAt) >= start)
      const page = { source: 'Synthetic demo history', version: 'layout-v1', startUtc: new Date(start).toISOString(), endUtc: new Date(end).toISOString(), listedAt: new Date(end - step).toISOString(), candles, nextBefore: candles[0]?.startedAt || null }
      const mode = layout.mode; layout.mode = 'ok'
      if (mode === 'hold') return new Promise(resolve => { layout.release = fail => resolve(fail ? Response.json({ message: 'Fixture 503' }, { status: 503 }) : Response.json(page)) })
      return Response.json(page)
    }
    if (p.endsWith('/candles')) return Response.json(Array.from({ length: 72 }, (_, i) => ({ startedAt: new Date(end - (72 - i) * step).toISOString(), open: 100, high: 105, low: 98, close: 102, volume: i + 1 })))
    const data = { '/market/stocks': [stock], '/auth/me': user, '/market/settings': { code: 'NPR', symbol: 'Rs.' }, '/investor/orders/open': [], '/investor/orders': [], '/investor/trades': [], '/investor/portfolio': { holdings: [] }, '/investor/wallet': { balance: 1000 }, '/market/stocks/1/orderbook': { stockId: 1, symbol: 'TEST', currentPrice: 100, buys: [], sells: [] }, '/market/news': [] }[p]
    return Response.json(data ?? null, { status: data == null ? 404 : 200 })
  }
}
const server = createServer(async (req, res) => {
  try {
    const p = new URL(req.url, 'http://localhost').pathname
    if (p === '/investor/market') {
      res.setHeader('content-type', 'text/html')
      res.end((await readFile(join(dist, 'index.html'), 'utf8')).replace('<head>', `<head><script>(${fixture})();</script>`))
    } else if (/^\/assets\/[\w.-]+$/.test(p)) {
      res.setHeader('content-type', p.endsWith('.css') ? 'text/css' : 'text/javascript')
      res.end(await readFile(join(dist, p)))
    } else { res.writeHead(404); res.end() }
  } catch { res.writeHead(500); res.end() }
}).listen(0, '127.0.0.1')
await once(server, 'listening')
const profile = await mkdtemp(join(tmpdir(), 'chart-layout-chrome-'))
const chrome = spawn(process.env.CHROME_BIN || 'chromium', ['--headless', '--no-sandbox', '--disable-dev-shm-usage', '--disable-gpu', '--disable-background-networking', '--window-size=1600,1200', '--remote-debugging-port=0', `--user-data-dir=${profile}`, 'about:blank'], { stdio: 'ignore' })
let ws
const report = { observations: [], failures: [], checks: [] }
try {
  let target
  for (let i = 0; i < 100 && !target; i++) {
    try {
      const port = (await readFile(join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0]
      target = (await (await fetch(`http://127.0.0.1:${port}/json/list`)).json()).find(x => x.type === 'page')
    } catch { /* Chrome is starting. */ }
    if (!target) await sleep(50)
  }
  assert.ok(target, 'Chrome CDP target')
  ws = new WebSocket(target.webSocketDebuggerUrl); await once(ws, 'open')
  let id = 0
  const pending = new Map()
  ws.addEventListener('message', e => {
    const m = JSON.parse(e.data), p = pending.get(m.id)
    if (p) { pending.delete(m.id); if (m.error) p.reject(Error(m.error.message)); else p.resolve(m.result) }
  })
  const send = (method, params = {}) => new Promise((resolve, reject) => { pending.set(++id, { resolve, reject }); ws.send(JSON.stringify({ id, method, params })) })
  const ev = async expression => {
    const r = await send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true })
    if (r.exceptionDetails) throw Error(JSON.stringify(r.exceptionDetails))
    return r.result.value
  }
  const until = async (expression, label) => { for (let i = 0; i < 200; i++) { if (await ev(expression)) return; await sleep(25) } throw Error(label + ' ' + JSON.stringify(await ev(`({focus:document.activeElement?.outerHTML,open:!!document.querySelector('dialog[open]'),keys:layout.keys})`))) }
  const click = label => ev(`[...document.querySelectorAll('button')].find(e=>e.textContent===${JSON.stringify(label)}).click()`)
  const key = async (key, code, windowsVirtualKeyCode, extra = {}) => {
    await send('Input.dispatchKeyEvent', { type: extra.text ? 'keyDown' : 'rawKeyDown', key, code, windowsVirtualKeyCode, nativeVirtualKeyCode: windowsVirtualKeyCode, ...extra })
    await send('Input.dispatchKeyEvent', { type: 'keyUp', key, code, windowsVirtualKeyCode, nativeVirtualKeyCode: windowsVirtualKeyCode, ...extra })
  }
  const pan = async () => { await ev(`document.querySelector('.mc-plot').focus()`); await key('ArrowRight', 'ArrowRight', 39, { modifiers: 8 }) }
  const measure = () => ev(`(() => {
    const q=s=>document.querySelector(s), rect=e=>e?.getBoundingClientRect().toJSON(), pane=q('.market-chart'), svg=q('.mc-plot'), dialog=q('.mc-dialog[open]')
    const text=[...svg.querySelectorAll('text')].map(e=>({text:e.textContent,rect:rect(e),font:getComputedStyle(e).fontSize}))
    const controls=[...pane.querySelectorAll('button,select,[role=slider]')].map(e=>({label:e.getAttribute('aria-label')||e.textContent,rect:rect(e),tabIndex:e.tabIndex,disabled:e.disabled||false}))
    return {svg:rect(svg),viewBox:svg.getAttribute('viewBox'),pane:rect(pane),host:rect(q('.mt-chart-host')),footer:rect(q('.mc-footer')),book:rect(q('.mt-book')),activity:rect(q('.mt-activity')),priceAxis:rect(q('.mc-price-axis')),volume:rect(q('.mc-volume')),priceClip:{height:svg.querySelector('clipPath rect').getBBox().height * svg.getScreenCTM().d},rsi:rect(q('.mc-rsi')),macd:rect(q('.mc-macd')),ma:!!q('.mc-ma'),text,controls,caption:q('.mc-history-caption')?.textContent,warning:q('.mc-warning')?.textContent,warningRect:rect(q('.mc-warning')),loading:!!q('.mc-history-loading'),bars:q('.mc-volume').children.length,anchor:Number(q('.mc-readout').textContent.match(/V ([0-9,]+)/)[1].replaceAll(',','')),requests:layout.requests,errors:layout.errors,writes:layout.writes,keys:layout.keys,focus:document.activeElement?.getAttribute('aria-label'),scrollY,documentWidth:document.documentElement.scrollWidth,clientWidth:document.documentElement.clientWidth,dialog:rect(dialog),dialogScrollHeight:dialog?.scrollHeight,dialogClientHeight:dialog?.clientHeight,viewport:{width:innerWidth,height:innerHeight}}
  })()`)
  const check = (condition, message) => { if (!condition) report.failures.push(message) }
  const snap = async (label, studies = false) => {
    await sleep(150) // allow the real SVG ResizeObserver and React layout to settle
    const s = await measure(); report.observations.push({ label, ...s })
    const min = s.pane.width <= 600 ? 280 : 144
    check(s.svg.height >= min - .5, `${label}: actual SVG ${s.svg.height}px < ${min}px`)
    check(s.priceClip.height >= (studies ? 120 : 85), `${label}: insufficient candle pane ${s.priceClip.height}`)
    check(s.volume.height >= 14, `${label}: insufficient volume ${s.volume.height}`)
    check(s.text.every(t => t.rect.height >= 9.5), `${label}: scaled/unreadable SVG labels`)
    const priceTicks = s.text.filter(t => /^\d+\.\d\d$/.test(t.text)).sort((a,b)=>a.rect.y-b.rect.y)
    // Exclude the last-price badge; ordinary price ticks have a dedicated class.
    const ticks = await ev(`[...document.querySelectorAll('.mc-price-tick-text')].map(e=>e.getBoundingClientRect().toJSON())`)
    check(ticks.every((t,i)=>!i || t.top>=ticks[i-1].bottom+1), `${label}: overlapping price tick labels`)
    check(priceTicks.length >= 4, `${label}: missing price labels`)
    check(s.documentWidth <= s.clientWidth, `${label}: horizontal document overflow`)
    check(s.caption.includes('Pre-listing · simulated, not executed trades'), `${label}: disclosure lost`)
    check(s.controls.every(c => c.rect.width > 0 && c.rect.height > 0 && c.rect.left >= s.pane.left - 1 && c.rect.right <= s.pane.right + 1 && c.rect.bottom <= s.pane.bottom + 1 && c.tabIndex >= 0), `${label}: clipped/inaccessible control`)
    if (!s.dialog) {
      check(s.host.bottom >= s.pane.bottom - 1, `${label}: card overflowed fixed host`)
      check(s.activity.top >= s.pane.bottom, `${label}: activity overlap`)
      if (s.viewport.width <= 860) check(s.book.top >= s.pane.bottom, `${label}: order book overlap`)
    } else check(s.dialog.top >= 0 && s.dialog.bottom <= s.viewport.height, `${label}: dialog exceeds viewport`)
    if (studies) check(s.ma && s.rsi?.height >= 11 && s.macd?.height >= 11, `${label}: studies not visible`)
    // Both full-document and viewport captures: the card is allowed to be taller than a phone.
    const shot = await send('Page.captureScreenshot', { format: 'png', captureBeyondViewport: true, clip: { x: 0, y: 0, width: s.viewport.width, height: await ev('Math.min(document.documentElement.scrollHeight,2200)'), scale: 1 } })
    await writeFile(join(out, `${label}.png`), Buffer.from(shot.data, 'base64'))
    return s
  }
  const setup = async (width, height) => {
    await send('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false })
    await send('Page.bringToFront')
    await send('Page.navigate', { url: 'about:blank' })
    await until(`location.href==='about:blank'`, 'fresh document')
    await send('Page.navigate', { url: `http://127.0.0.1:${server.address().port}/investor/market` })
    await until(`!!document.querySelector('.mc-plot')`, 'live plot')
    await sleep(150)
    const live = await measure()
    report.observations.push({ label: `${width}x${height}-live-idle`, ...live })
    await click('History'); await until(`!!document.querySelector('[role=switch]')`, 'history menu')
    await ev(`document.querySelector('[role=switch]').click()`)
    await until(`layout.requests.length===1 && !!document.querySelector('.mc-history-caption') && !!document.querySelector('.mc-plot')`, 'synthetic')
    await ev(`(()=>{const input=document.querySelector('input[type=date]');input.value='2026-01-02';input.form.requestSubmit()})()`)
    await until(`layout.requests.length===2 && !document.querySelector('.mc-history-loading')`, 'date jump')
  }
  const widths = process.env.LAYOUT_EXPANDED_ONLY ? [] : process.env.LAYOUT_WIDTHS ? process.env.LAYOUT_WIDTHS.split(',').map(Number) : [320,390,861,1024,1440]
  for (const width of widths) {
    await setup(width, 844)
    const label = `${width}-embedded`
    let s = await snap(`${label}-normal`)
    assert.equal(s.bars, 72); assert.equal(s.anchor, 1000)
    // All studies are part of this layout defect's success case, not a separate chart harness.
    await click('RSI'); await click('MACD')
    s = await snap(`${label}-all-studies`, true)
    await ev(`layout.mode='hold'`); await pan()
    await until(`!!document.querySelector('.mc-history-loading')`, 'held newer loading')
    s = await snap(`${label}-loading`, true)
    assert.equal(s.anchor, 1000); assert.equal(s.bars, 72)
    await ev('layout.release(true)')
    await until(`!!document.querySelector('.mc-warning')`, '503 error')
    await ev(`document.querySelector('.mc-warning button').focus()`)
    s = await snap(`${label}-focused-error`, true)
    assert.equal(s.anchor, 1000); assert.equal(s.bars, 72)
    const failed = s.requests.at(-1), count = s.requests.length
    await sleep(100); assert.equal((await measure()).requests.length, count)
    await ev(`layout.mode='hold'`)
    await key('Enter', 'Enter', 13, { text: '\r', unmodifiedText: '\r' })
    await until(`!!document.querySelector('.mc-history-loading')`, 'native Retry loading')
    s = await snap(`${label}-retry-loading`, true)
    assert.equal(s.requests.at(-1), failed)
    await ev('layout.release(false)')
    await until(`!document.querySelector('.mc-warning') && !document.querySelector('.mc-history-loading')`, 'recovery')
    s = await snap(`${label}-recovered`, true)
    assert.equal(s.anchor, 1005); assert.equal(s.bars, 72)
    assert.deepEqual(s.errors, []); assert.deepEqual(s.writes, [])
    assert.ok(s.keys.some(k => k.key === 'Enter' && k.trusted))
    // Normal page scrolling must reach the complete footer above the sticky order dock.
    await ev(`document.querySelector('.mc-footer').scrollIntoView({block:'center'})`)
    await sleep(100)
    check(await ev(`(()=>{const footer=document.querySelector('.mc-footer'),r=footer.getBoundingClientRect(),dock=document.querySelector('.mt-dock')?.getBoundingClientRect();return r.top>=0 && r.bottom<=(dock?.top??innerHeight) && [...footer.querySelectorAll('button')].every(e=>{const b=e.getBoundingClientRect(),hit=document.elementFromPoint(b.x+b.width/2,b.y+b.height/2);return hit===e||e.contains(hit)})})()`), `${width}: footer obscured by sticky dock`)
    // Trusted wheel away from the plot scrolls the page rather than becoming trapped.
    await ev('scrollTo(0,0)')
    await sleep(100)
    const before = await ev('scrollY')
    await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: 5, y: 120 })
    await send('Input.dispatchMouseEvent', { type: 'mouseWheel', x: 5, y: 120, deltaX: 0, deltaY: 120 })
    await sleep(300)
    const after = await ev('scrollY')
    check(after > before, `${width}: ordinary page wheel did not scroll (${before}→${after})`)
    report.checks.push(`${width}: normal, all studies, held load, focused 503, exact native Retry, recovery, flow, dock and page scroll`)
  }
  // Portrait, short portrait, and landscape dialog: contained scrolling, real Escape and focus restoration.
  for (const [width, height] of (process.env.LAYOUT_EMBEDDED_ONLY ? [] : process.env.LAYOUT_EXPANDED_CASE ? [process.env.LAYOUT_EXPANDED_CASE.split('x').map(Number)] : [[320,568],[844,390],[1440,844]])) {
    await setup(width, height)
    await click('RSI'); await click('MACD')
    await ev(`document.querySelector('[aria-label="Expand chart"]').scrollIntoView({block:'center'})`)
    const expand = await ev(`(()=>{const r=document.querySelector('[aria-label="Expand chart"]').getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2}})()`)
    await send('Input.dispatchMouseEvent', { type: 'mousePressed', button: 'left', clickCount: 1, ...expand })
    await send('Input.dispatchMouseEvent', { type: 'mouseReleased', button: 'left', clickCount: 1, ...expand })
    await until(`!!document.querySelector('dialog[open] .mc-plot')`, 'expanded chart')
    // Check Escape before capture/hover work can open a native SVG title tooltip.
    await ev(`document.querySelector('[aria-label="Restore chart"]').focus()`)
    await key('Escape', 'Escape', 27)
    await until(`!document.querySelector('dialog[open]') && document.activeElement?.getAttribute('aria-label')==='Expand chart'`, 'Escape focus restoration')
    await key('Enter', 'Enter', 13, { text: '\r', unmodifiedText: '\r' })
    await until(`!!document.querySelector('dialog[open] .mc-plot')`, 'reopened expanded chart')
    await snap(`${width}x${height}-expanded`, true)
    await ev(`document.querySelector('.mc-footer').scrollIntoView({block:'end'})`)
    await sleep(100)
    const reached = await ev(`(()=>{const dialog=document.querySelector('.mc-dialog');return {footer:document.querySelector('.mc-footer').getBoundingClientRect().toJSON(),dialog:dialog.getBoundingClientRect().toJSON(),scrollTop:dialog.scrollTop,scrollHeight:dialog.scrollHeight,clientHeight:dialog.clientHeight}})()`)
    report.observations.push({label:`${width}x${height}-expanded-footer-scroll`,...reached})
    check(reached.footer.top >= reached.dialog.top && reached.footer.bottom <= reached.dialog.bottom + 1, `${width}x${height}: expanded footer unreachable ${JSON.stringify(reached)}`)
    await ev(`document.querySelector('[aria-label="Restore chart"]').scrollIntoView({block:'start'})`)
    await sleep(100)
    check(await ev(`(()=>{const e=document.querySelector('[aria-label="Restore chart"]'),r=e.getBoundingClientRect(),hit=document.elementFromPoint(r.x+r.width/2,r.y+r.height/2);return hit===e||e.contains(hit)})()`), `${width}x${height}: expanded Close unreachable`)
    const shot = await send('Page.captureScreenshot', { format: 'png', captureBeyondViewport: false })
    await writeFile(join(out, `${width}x${height}-expanded-viewport.png`), Buffer.from(shot.data, 'base64'))
    await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: 0, y: 0 })
    await sleep(150)
    await ev(`document.querySelector('[aria-label="Restore chart"]').focus()`)
    await key('Enter', 'Enter', 13, { text: '\r', unmodifiedText: '\r' })
    await until(`!document.querySelector('dialog[open]') && document.activeElement?.getAttribute('aria-label')==='Expand chart'`, 'Close focus restoration')
    report.checks.push(`${width}x${height}: expanded plot, contained scroll, full footer, Close, trusted Escape and restored focus`)
  }
  assert.deepEqual(report.failures, [])
  console.log(JSON.stringify({ result: 'pass', checks: report.checks, observations: report.observations.length, evidence: out }, null, 2))
} catch (error) {
  report.error = String(error.stack); console.error(error); process.exitCode = 1
} finally {
  await writeFile(join(out, 'geometry.json'), JSON.stringify(report, null, 2))
  ws?.close(); chrome.kill(); server.close()
  await once(chrome, 'close'); await rm(profile, { recursive: true, force: true, maxRetries: 5 })
}
