// Isolated browser smoke: CHROME_BIN=/path/to/chrome node tests/chart-browser.mjs
// Build the real chart, never start the app or contact the exchange.
import { build } from 'vite'
import { mkdtemp, writeFile, rm } from 'node:fs/promises'
import { execFile } from 'node:child_process'
import { promisify } from 'node:util'
import { join } from 'node:path'
import { tmpdir } from 'node:os'
import { fileURLToPath, pathToFileURL } from 'node:url'
import assert from 'node:assert/strict'

async function scenario() {
  const sleep = n => new Promise(resolve => setTimeout(resolve, n))
  async function until(fn) { for (let i=0;i<80;i++) { if(fn()) return; await sleep(20) } throw Error(`Missing: ${fn}`) }
  const get = selector => document.querySelector(selector)
  const read = () => get('.mc-readout')?.textContent ?? ''
  const key = (key, shiftKey=false) => get('.mc-plot').dispatchEvent(new KeyboardEvent('keydown',{ key, shiftKey, bubbles:true }))
  const press = name => get(`button[aria-label="${name}"]`).click()
  const bucket = Math.floor(Date.now()/900000)*900000
  const candles = Array.from({length:100}, (_,i) => ({ startedAt:new Date(bucket-(99-i)*900000).toISOString(), open:i+9, high:i+12, low:i+8, close:i+10, volume:i }))
  let response = candles, path, hungSignal, demoMode='ready', late
  const counts = []
  window.fetch = async (url, opts) => {
    if (url.includes('/demo-candles?')) {
      const p=new URL(url,'https://fixture.invalid').searchParams
      if(p.get('limit')!=='300') throw Error('Unbounded page')
      const end=Date.parse('2026-03-01T00:00:00Z'), start=Date.parse('2024-03-01T00:00:00Z'), step=Number(p.get('seconds'))*1000
      const before=p.get('before'), top=Math.min(end, before ? Math.ceil(Date.parse(before)/step)*step : end)
      const bars=Array.from({length:300},(_,i)=>({...candles[i%100], startedAt:new Date(top-(300-i)*step).toISOString()})).filter(b=>Date.parse(b.startedAt)>=start)
      path=url
      if(demoMode==='unavailable') return Response.json({message:'Demo history has not been published.'},{status:503})
      if(demoMode==='empty') bars.length=0
      if(demoMode==='delayed') return new Promise(resolve=>{late=()=>resolve(Response.json(null))})
      return Response.json({source:'Synthetic demo history',version:'fixture',startUtc:new Date(start),endUtc:new Date(end),listedAt:'2026-02-28T23:59:59Z',candles:bars,nextBefore:bars.length && Date.parse(bars[0].startedAt)>start ? bars[0].startedAt:null})
    }
    if(opts?.method !== 'GET' || !url.startsWith('/api/market/stocks/2/candles?')) throw Error('Unexpected request')
    path=url; counts.push(Number(new URL(url,'https://fixture.invalid').searchParams.get('count')))
    if (counts.length===2) { hungSignal=opts.signal; return new Promise(()=>{}) }
    return Response.json(response)
  }
  try {
    window.mountChart()
    await until(()=>read().includes('C 109.00')); await until(()=>get('.mc-plot').getBoundingClientRect().height>150)
    if (!path.endsWith('seconds=900&count=300')) throw Error('Wrong initial path')
    key('ArrowLeft'); await until(()=>read().includes('C 108.00') && read().includes('NPT'))
    key('ArrowLeft',true); await until(()=>read().includes('C 104.00'))
    const plotWidth=get('.mc-plot').getBoundingClientRect().width
    if (plotWidth > innerWidth || document.documentElement.scrollWidth > innerWidth) throw Error('Width overflow')
    press('Zoom in'); await until(()=>get('.mc-plot').querySelectorAll('rect[opacity=".5"]').length===60)
    press('Expand chart'); await until(()=>get('dialog:modal')); press('Restore chart'); await until(()=>!get('dialog'))
    if (!read().includes('C 104.00')) throw Error('Restore lost pan')
    for (const style of ['Line','Area','OHLCV','Candles']) {const s=get('select');s.value=style;s.dispatchEvent(new Event('change',{bubbles:true}));await sleep(20);if(s.value!==style)throw Error('Style failed')}
    press('Wilder RSI 14'); await until(()=>read().includes('RSI 14 100.00'))
    response=candles.slice(-2)
    await sleep(12000); await until(()=>get('.mc-warning')?.textContent.includes('Showing last received candles.'))
    if (!hungSignal?.aborted || !read().includes('C 104.00')) throw Error('Timeout lost the historical view or failed to abort')
    await sleep(4000); await until(()=>counts.length===3 && !get('.mc-warning'))
    if (!read().includes('C 104.00') || counts.slice(1).some(n=>n<2 || n>3)) throw Error(`Bad recovery, requests: ${counts}`)
    document.body.dataset.counts=counts.join(',')
    response=[]; [...document.querySelectorAll('button')].find(b=>b.textContent==='1D').click()
    await until(()=>document.body.textContent.includes('No candles for this interval.') && path.endsWith('seconds=86400&count=300'))
    const button=text=>[...document.querySelectorAll('button')].find(b=>b.textContent===text)
    button('History').click(); await until(()=>get('[role=switch]')); get('[role=switch]').click()
    await until(()=>get('.mc-history-caption')?.textContent.includes('Pre-listing') && get('.mc-plot'))
    for (const [label,seconds] of Object.entries({'1m':60,'5m':300,'15m':900,'30m':1800,'1H':3600,'4H':14400,'1D':86400})) {
      button(label).click(); await until(()=>path.includes(`demo-candles?seconds=${seconds}&`) && get('.mc-plot'))
    }
    press('Expand chart'); await until(()=>get('dialog:modal')); button('History').click(); await until(()=>get('input[type=date]')?.offsetWidth)
    const date=get('input[type=date]'); date.value='2024-03-02'; date.form.requestSubmit()
    await until(()=>decodeURIComponent(path).includes('before=2024-03-02T18:15:00.000Z') && get('.mc-plot'))
    if(!button('Older').disabled) throw Error('Earliest page should disable Older')
    if(!read().includes('SMA 14 —')) throw Error('Unavailable warmup at the publication start')
    button('Newer').click(); await until(()=>!button('Older').disabled && get('.mc-plot'))
    button('Older').click(); await until(()=>button('Older').disabled && get('.mc-plot'))
    press('Restore chart'); await until(()=>!get('dialog')); button('History').click(); await until(()=>get('input[type=date]')?.offsetWidth)
    if(get('input[type=date]').getBoundingClientRect().right>innerWidth) throw Error('History popover overflows')
    demoMode='unavailable'; button('5m').click(); await until(()=>get('.mc-empty')?.textContent.includes('Synthetic history unavailable'))
    if(!get('.mc-empty').textContent.includes('not been published')) throw Error('Missing publication status')
    if(get('.mc-plot')) throw Error('Unavailable page retained candles')
    demoMode='empty'; button('Retry').click(); await until(()=>get('.mc-empty')?.textContent.includes('No synthetic candles'))
    demoMode='delayed'; button('15m').click(); await until(()=>late)
    demoMode='ready'; button('1H').click(); await until(()=>get('.mc-plot')); late(); await sleep(20)
    if(!get('.mc-plot') || get('.mc-warning')) throw Error('Superseded demo page replaced chart')
    button('History').click(); await until(()=>get('[role=switch]')); get('[role=switch]').click()
    await until(()=>!get('.mc-history-caption') && path.includes('/candles?'))
    get('[role=switch]').click(); await until(()=>get('.mc-history-caption') && get('.mc-plot'))
    if(read().includes('SMA 14 —')) throw Error('Missing warmup on recent page')
    if(document.querySelector('main').clientWidth>500) {
      press('Expand chart'); await until(()=>get('dialog:modal')); button('History').click(); await until(()=>get('[role=switch]'))
    } else button('History').click()
    document.body.dataset.result='pass'
  } catch(e) { document.body.dataset.result=e.message }
}
const root=fileURLToPath(new URL('../',import.meta.url))
const entry=fileURLToPath(new URL('./chart-browser-entry.mjs',import.meta.url))
const result=await build({root,configFile:false,logLevel:'error',define:{'process.env.NODE_ENV':'"production"'},build:{write:false,lib:{entry,name:'ChartTest',formats:['iife']}}})
const {output}=Array.isArray(result)?result[0]:result
const dir=await mkdtemp(join(tmpdir(),'stock-chart-'))
try {
  await writeFile(join(dir,'chart.js'),output.find(f=>f.type==='chunk').code)
  const css=output.find(f=>f.fileName.endsWith('.css')).source
  for(const [label,width,height] of [['desktop',780,480],['mobile',350,395]]) {
    const file=join(dir,`${label}.html`)
    await writeFile(file,`<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width"><style>body{margin:0;font:14px system-ui}main{width:${width}px;height:${height}px}${css}</style><main></main><script src="chart.js"></script><script>(${scenario})()</script>`)
    const capture=process.env.CHART_CAPTURE_DIR?[`--screenshot=${join(process.env.CHART_CAPTURE_DIR,`history-${label}.png`)}`]:[]
    const {stdout,stderr}=await promisify(execFile)(process.env.CHROME_BIN || 'chromium',['--headless','--no-sandbox','--disable-dev-shm-usage','--disable-gpu','--disable-background-networking',`--user-data-dir=${dir}/${label}`,`--window-size=${width},${height}`,'--virtual-time-budget=25000',...capture,'--dump-dom',pathToFileURL(file).href],{maxBuffer:2e6,timeout:60000})
    const status = stdout.match(/<body[^>]*data-result="([^"]*)"/)?.[1]
    if (!stdout) console.error(stderr.slice(-1200))
    assert.equal(status,'pass',`${label} interactions: ${stdout.match(/<body[^>]*>/)?.[0] ?? stdout.slice(0,400)} · ${stdout.match(/<main>.*?<\/main>/s)?.[0].slice(0,400)}`)
    console.log(`${label}: live counts ${stdout.match(/data-counts="([\d,]+)"/)[1]}; 7 synthetic intervals, NPT jump, pages, retry, stale result, source toggle and expanded controls passed`)
  }
} finally { await rm(dir,{recursive:true,force:true,maxRetries:5}) }
