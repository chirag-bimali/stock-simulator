// Real chart regression; isolated synthetic fixture, no exchange or credentials.
import { build } from 'vite'
import { mkdtemp, writeFile, rm, readFile } from 'node:fs/promises'
import { execFile, spawn } from 'node:child_process'
import { promisify } from 'node:util'
import { join } from 'node:path'
import { tmpdir } from 'node:os'
import { fileURLToPath, pathToFileURL } from 'node:url'
import assert from 'node:assert/strict'

async function scenario() {
  const sleep = n => new Promise(resolve => setTimeout(resolve, n))
  const get = s => document.querySelector(s)
  const button = text => [...document.querySelectorAll('button')].find(b => b.textContent === text)
  const until = async (fn, label) => { for (let i=0;i<200;i++) { if(fn()) return; await sleep(20) } throw Error(label) }
  const key = direction => get('.mc-plot').dispatchEvent(new KeyboardEvent('keydown', { key: direction, shiftKey: true, bubbles: true }))
  const read = () => get('.mc-readout')?.textContent
  const requests = []
  const step = 900000, end = Date.parse('2026-03-01T00:00:00Z'), start = end - 10000*step
  let release
  window.fetch = async (url, opts) => {
    if (!url.includes('/demo-candles?')) return Response.json([])
    requests.push(url)
    const p = new URL(url, 'https://fixture.invalid').searchParams
    const top = Math.min(end, p.has('before') ? Date.parse(p.get('before')) : end)
    const bars = Array.from({length:300},(_,i) => {
      const t=top-(300-i)*step, v=(t-start)/step
      return { startedAt:new Date(t).toISOString(), open:v, high:v+2, low:v-1, close:v+1, volume:v }
    }).filter(b=>Date.parse(b.startedAt)>=start)
    const response = () => Response.json({source:'Synthetic demo history', version:'fixture', startUtc:new Date(start).toISOString(), endUtc:new Date(end).toISOString(), listedAt:new Date(end-step).toISOString(), candles:bars, nextBefore:bars.length && Date.parse(bars[0].startedAt)>start ? bars[0].startedAt : null})
    if(requests.length===2) return new Promise(resolve=>{ release=()=>resolve(response()); opts.signal.addEventListener('abort',()=>resolve(response()),{once:true}) })
    return response()
  }
  try {
    window.mountChart()
    await until(()=>button('History'),'History')
    button('History').click(); await until(()=>get('[role=switch]'),'switch'); get('[role=switch]').click()
    await until(()=>get('.mc-plot'),'plot')
    await sleep(200)
    if(requests.length!==1) throw Error('Mount walked history')
    for(let i=0;i<40;i++){ key('ArrowLeft'); await sleep(5) }
    await until(()=>requests.length===2,'72-bar pan never requested older history without Older/zoom')
    const pinned=read()
    await sleep(100)
    if(read()!==pinned) throw Error('Delayed request moved anchor without data')
    release()
    await until(()=>!get('.mc-history-loading'),'load complete')
    if(read()===pinned) throw Error('Clamped input was not consumed after load')
    if(get('.mc-plot').querySelectorAll('rect[opacity=".5"]').length!==72) throw Error('Pan changed zoom')
    // Loaded-only navigation must not reset the session or issue another request.
    const loadedRequests=requests.length
    key('ArrowRight'); await sleep(40)
    if(requests.length!==loadedRequests) throw Error('Loaded navigation fetched a new session')
    // Accessible one-window controls use that same pan operation.
    const before=read(); button('Newer').focus(); button('Newer').click(); await sleep(40)
    if(read()===before) throw Error('Newer did not pan')
    button('Older').click(); await sleep(40)
    if(read()!==before) throw Error('Older/Newer did not preserve the one-window anchor')
    const volume = () => Number(read().match(/V ([\d,]+)/)[1].replaceAll(',',''))
    const check = () => {
      if(get('.mc-warning')) throw Error(get('.mc-warning').textContent)
      if(read().includes('SMA 14 —')) throw Error('Eviction lost indicator warmup')
      if(get('.mc-history-boundary')?.textContent) throw Error('Eviction reported a false publication boundary')
    }
    const travel = async (direction,count) => {
      const previous=volume()
      button(direction<0?'Older':'Newer').click()
      await until(()=>volume()===previous+direction*count && !get('.mc-history-loading'),`Travel ${direction} at ${count} bars: ${volume()} expected ${previous+direction*count}`)
      check()
    }
    const origin=volume()
    for(let i=0;i<34;i++) await travel(-1,72)
    const olderRequests=requests.length
    if(olderRequests<=5) throw Error('Five-page travel ceiling')
    for(let i=0;i<34;i++) await travel(1,72)
    if(volume()!==origin || requests.length<=olderRequests) throw Error('Reverse failed to reload evicted newer buckets')
    button('Stretch').click(); await sleep(20)
    const manual=get('.mc-price-axis').getAttribute('aria-valuenow')
    for(let i=0;i<20 && !get('button[aria-label="Zoom out"]').disabled;i++) {get('button[aria-label="Zoom out"]').click();await sleep(20)}
    await until(()=>get('.mc-plot').querySelectorAll('rect[opacity=".5"]').length===1200 && !get('.mc-history-loading'),'maximum 1200-bar zoom')
    if(volume()!==origin) throw Error('Outward zoom/loading moved pinned newest timestamp')
    for(let i=0;i<2;i++) await travel(-1,1200)
    for(let i=0;i<2;i++) await travel(1,1200)
    if(volume()!==origin || get('.mc-price-axis').getAttribute('aria-valuenow')!==manual) throw Error('Deep travel changed right-edge anchor or manual price scale')
    // Exercise the real Plot pointer-to-signed-step path, not only buttons/keys.
    const svg=get('.mc-plot'), bounds=svg.getBoundingClientRect()
    svg.dispatchEvent(new PointerEvent('pointerdown',{pointerId:8,pointerType:'mouse',button:0,clientX:bounds.left+200,clientY:bounds.top+60,bubbles:true}))
    svg.dispatchEvent(new PointerEvent('pointermove',{pointerId:8,pointerType:'mouse',buttons:1,clientX:bounds.left+240,clientY:bounds.top+60,bubbles:true}))
    svg.dispatchEvent(new PointerEvent('pointerup',{pointerId:8,pointerType:'mouse',button:0,clientX:bounds.left+240,clientY:bounds.top+60,bubbles:true}))
    await sleep(40)
    if(volume()>=origin) throw Error('Pointer drag did not navigate toward older timestamps')
    document.body.dataset.result='pass'
    document.body.dataset.requests=String(requests.length)
  } catch(e) { document.body.dataset.result=e.message }
}
async function faultScenario(mode) {
  const sleep=n=>new Promise(resolve=>setTimeout(resolve,n))
  const get=s=>document.querySelector(s)
  const button=text=>[...document.querySelectorAll('button')].find(b=>b.textContent===text)
  const until=async(fn,label)=>{for(let i=0;i<600;i++){if(fn())return;await sleep(20)}throw Error(label)}
  const key=key=>get('.mc-plot').dispatchEvent(new KeyboardEvent('keydown',{key,shiftKey:true,bubbles:true}))
  const read=()=>get('.mc-readout')?.textContent
  const requests=[]
  const start=Date.parse('2026-01-01T00:00:00Z'),end=Date.parse('2026-03-01T00:00:00Z')
  let release,heldSignal,armed=false,publication='v1'
  window.continuousRequests=requests
  window.fetch=async(url,opts)=>{
    const p=new URL(url,'https://fixture.invalid').searchParams
    const step=Number(p.get('seconds'))*1000
    const top=Math.min(end,p.has('before')?Math.ceil(Date.parse(p.get('before'))/step)*step:end)
    const bars=Array.from({length:300},(_,i)=>{
      const t=top-(300-i)*step,v=Math.round((t-start)/step)
      return {startedAt:new Date(t).toISOString(),open:v,high:v+2,low:v-1,close:v+1,volume:v}
    }).filter(b=>Date.parse(b.startedAt)>=start)
    if(!url.includes('/demo-candles?')) return Response.json(bars)
    requests.push(url)
    const page={source:'Synthetic demo history',version:publication,startUtc:new Date(start).toISOString(),endUtc:new Date(end).toISOString(),listedAt:new Date(end-1000).toISOString(),candles:bars,nextBefore:bars.length&&Date.parse(bars[0].startedAt)>start?bars[0].startedAt:null}
    if(armed){
      armed=false
      if(mode==='503')return Response.json({message:'Offline fixture'},{status:503})
      if(mode==='nonprogress')return Response.json({...page,candles:[],nextBefore:null})
      if(mode==='publication'){publication='v2';return Response.json({...page,version:publication})}
      heldSignal=opts.signal
      return new Promise(resolve=>{release=()=>resolve(Response.json(page))})
    }
    return Response.json(page)
  }
  try {
    window.mountChart();await until(()=>button('History'),'History')
    button('History').click();await until(()=>get('[role=switch]'),'switch');get('[role=switch]').click()
    await until(()=>get('.mc-plot')&&requests.length===1,'initial chart')
    if(mode==='keyboard'){document.body.dataset.ready='1';return}
    armed=true
    for(let i=0;i<40;i++){key('ArrowLeft');await sleep(5)}
    await until(()=>requests.length===2,'pan request')
    if(['503','timeout','nonprogress','publication'].includes(mode)){
      await until(()=>get('.mc-warning'),'latched directional error')
      if(!get('.mc-plot'))throw Error('Error erased plot')
      if(mode==='timeout'&&!heldSignal.aborted)throw Error('Timeout did not abort transport')
      const pinned=read(),failed=requests[1]
      await sleep(500)
      if(requests.length!==2||read()!==pinned)throw Error('Failure retried or moved without input')
      for(let i=0;i<20;i++){key('ArrowLeft');await sleep(2)}
      await sleep(100)
      if(requests.length!==2)throw Error('Repeated drag bypassed error latch')
      if(mode==='publication'){
        if(!button('Reload history'))throw Error('Publication change lacks reload action')
        button('Reload history').click()
        await until(()=>requests.length===3&&!get('.mc-warning')&&get('.mc-plot'),'publication reload')
        if(new URL(requests[2],'https://fixture.invalid').searchParams.has('before'))throw Error('Reload did not reset entry query')
      }else{
        button('Retry').focus();button('Retry').click()
        await until(()=>requests.length===3&&!get('.mc-warning')&&!get('.mc-history-loading'),'exact retry')
        if(requests[2]!==failed)throw Error('Retry changed the failed URL')
        if(mode==='timeout'){const accepted=read();release();await sleep(40);if(read()!==accepted)throw Error('Late timed-out result mutated retry')}
      }
    }else{
      await until(()=>release,'held request')
      if(mode==='reversal')key('ArrowRight')
      if(mode==='interval')button('30m').click()
      if(mode==='date'){
        if(!get('input[type=date]')?.offsetWidth)button('History').click()
        const input=get('input[type=date]');input.value='2026-02-10';input.form.requestSubmit()
      }
      if(mode==='source')get('[role=switch]').click()
      if(mode==='stock')window.mountChart({stockId:3,symbol:'NEXT'})
      if(mode==='HGEN')window.mountChart({stockId:3,symbol:' hgen '})
      await until(()=>heldSignal.aborted,'superseded request abort')
      await until(()=>get('.mc-plot')&&!get('.mc-history-loading'),'replacement session')
      const pinned=read(),n=requests.length
      release();await sleep(100)
      if(read()!==pinned||get('.mc-warning')||requests.length!==n)throw Error(`Stale ${mode} result mutated replacement chart`)
      if(mode==='HGEN'){
        if(button('History'))throw Error('HGEN offered synthetic control')
        get('button[aria-label="Zoom out"]').click();await sleep(100)
        if(requests.length!==2)throw Error('HGEN requested synthetic data')
      }
      if(mode==='source'&&get('.mc-history-caption'))throw Error('Synthetic caption survived live switch')
      if(mode==='date'){
        key('ArrowLeft');await sleep(20)
        if(read()===pinned)throw Error('Date-entry pan did not move')
        button('History').click();await until(()=>get('input[type=date]')?.offsetWidth,'repeat date input')
        const input=get('input[type=date]');input.value='2026-02-10';input.form.requestSubmit()
        await until(()=>requests.length>n&&read()===pinned,'same date jump must reset the anchored entry session')
      }
    }
    document.body.dataset.result='pass'
  }catch(e){document.body.dataset.result=e.message}
}

async function boundaryScenario() {
  const sleep=n=>new Promise(resolve=>setTimeout(resolve,n))
  const get=s=>document.querySelector(s)
  const button=text=>[...document.querySelectorAll('button')].find(b=>b.textContent===text)
  const until=async(fn,label)=>{for(let i=0;i<200;i++){if(fn())return;await sleep(20)}throw Error(label)}
  const key=key=>get('.mc-plot').dispatchEvent(new KeyboardEvent('keydown',{key,shiftKey:true,bubbles:true}))
  const start=Date.parse('2026-01-01T00:07:00Z'),end=Date.parse('2026-01-04T12:07:00Z'),step=900000
  const floor=Math.floor(start/step)*step,requests=[]
  window.fetch=async url=>{
    if(!url.includes('/demo-candles?'))return Response.json([])
    const p=new URL(url,'https://fixture.invalid').searchParams
    const before=p.has('before')?Date.parse(p.get('before')):end
    if(before<floor||before>end)throw Error('Out-of-publication query')
    const top=Math.ceil(before/step)*step
    const candles=Array.from({length:300},(_,i)=>{
      const at=top-(300-i)*step,v=(at-floor)/step+1
      return{startedAt:new Date(at).toISOString(),open:v,high:v+2,low:v-1,close:v+1,volume:v}
    }).filter(b=>Date.parse(b.startedAt)>=floor)
    requests.push(url)
    return Response.json({source:'Synthetic demo history',version:'partial',startUtc:new Date(start).toISOString(),endUtc:new Date(end).toISOString(),listedAt:new Date(end-1000).toISOString(),candles,nextBefore:candles.length&&Date.parse(candles[0].startedAt)>floor?candles[0].startedAt:null})
  }
  try{
    window.mountChart();await until(()=>button('History'),'History')
    button('History').click();await until(()=>get('[role=switch]'),'switch');get('[role=switch]').click()
    await until(()=>get('.mc-plot'),'partial chart')
    if(!get('.mc-history-boundary')?.textContent.includes('End'))throw Error('Partial newest bucket lacks true end feedback')
    for(let i=0;i<8&&!button('Older').disabled;i++){button('Older').click();await sleep(40)}
    await until(()=>button('Older').disabled,'true partial floor')
    if(!get('.mc-history-boundary').textContent.includes('Start'))throw Error('Missing true start feedback')
    const floorRequests=requests.length
    for(let i=0;i<10;i++)key('ArrowLeft')
    await sleep(50);if(requests.length!==floorRequests)throw Error('Pan fetched below partial floor')
    const input=get('input[type=date]');input.value='2026-01-02';input.form.requestSubmit()
    await until(()=>decodeURIComponent(requests.at(-1)).includes('before=2026-01-02T18:15:00.000Z')&&!get('.mc-history-loading')&&get('.mc-plot'),'NPT entry cursor')
    if(button('Newer').disabled)throw Error('Date entry became newer ceiling')
    for(let i=0;i<8&&!button('Newer').disabled;i++){button('Newer').click();await sleep(40)}
    await until(()=>button('Newer').disabled,'partial newest bucket reached')
    if(!get('.mc-history-boundary').textContent.includes('End'))throw Error('Missing true end after date jump')
    const n=requests.length
    for(let i=0;i<10;i++)key('ArrowRight')
    await sleep(50);if(requests.length!==n)throw Error('Pan fetched beyond partial end')
    document.body.dataset.result='pass'
  }catch(e){document.body.dataset.result=e.message}
}

async function correctionScenario(mode) {
  const sleep=n=>new Promise(resolve=>setTimeout(resolve,n))
  const get=s=>document.querySelector(s)
  const button=text=>[...document.querySelectorAll('button')].find(b=>b.textContent===text)
  const until=async(fn,label)=>{for(let i=0;i<200;i++){if(fn())return;await sleep(20)}throw Error(label)}
  const key=key=>get('.mc-plot').dispatchEvent(new KeyboardEvent('keydown',{key,shiftKey:true,bubbles:true}))
  const volume=()=>Number(get('.mc-readout').textContent.match(/V ([\d,]+)/)[1].replaceAll(',',''))
  const bars=()=>get('.mc-plot').querySelectorAll('rect[opacity=".5"]').length
  const step=900000,entry=Date.parse('2026-01-02T18:15:00Z')
  const start=mode==='short'?entry-20*step+420000:entry-1000*step,end=entry+1000*step
  const floor=Math.floor(start/step)*step,requests=[],allRequests=[]
  let armed=false,release,heldSignal
  window.fetch=async(url,opts)=>{
    allRequests.push(url)
    if(!url.includes('/demo-candles?'))return Response.json([])
    const p=new URL(url,'https://fixture.invalid').searchParams
    const before=p.has('before')?Date.parse(p.get('before')):end
    if(before<floor||before>end)throw Error('Out-of-publication query')
    const top=Math.ceil(before/step)*step
    const candles=Array.from({length:300},(_,i)=>{
      const at=top-(300-i)*step,v=(at-floor)/step+1
      return{startedAt:new Date(at).toISOString(),open:v,high:v+2,low:v-1,close:v+1,volume:v}
    }).filter(b=>Date.parse(b.startedAt)>=floor)
    requests.push(url)
    const page={source:'Synthetic demo history',version:'correction-r2',startUtc:new Date(start).toISOString(),endUtc:new Date(end).toISOString(),listedAt:new Date(end-step).toISOString(),candles,nextBefore:candles.length&&Date.parse(candles[0].startedAt)>floor?candles[0].startedAt:null}
    if(armed){armed=false;heldSignal=opts.signal;return new Promise(resolve=>{release=()=>resolve(Response.json(page))})}
    return Response.json(page)
  }
  try{
    window.mountChart();await until(()=>button('History'),'History')
    button('History').click();await until(()=>get('[role=switch]'),'switch');get('[role=switch]').click()
    await until(()=>get('.mc-plot')&&requests.length===1,'latest chart')
    const input=get('input[type=date]');input.value='2026-01-02';input.form.requestSubmit()
    await until(()=>get('.mc-plot')&&requests.length===2&&!get('.mc-history-loading'),'date entry')
    await sleep(200) // Settle initial layout before the only pan and zoom inputs.
    const initial=volume()
    if(bars()!==(mode==='short'?20:72))throw Error(`Unexpected entry window: ${bars()}`)
    armed=true;key('ArrowRight')
    await until(()=>heldSignal&&get('.mc-history-loading')?.textContent.includes('newer'),'held newer loading')
    await sleep(100)
    if(volume()!==initial)throw Error('Delayed newer response moved the anchor before arrival')
    if(mode==='short'){
      release();await until(()=>!get('.mc-history-loading'),'newer response')
      if(volume()!==initial+5)throw Error(`Short entry moved ${volume()-initial} buckets instead of five`)
      if(bars()!==25)throw Error(`Short viewport was padded: ${bars()}`)
      await sleep(100);if(volume()!==initial+5)throw Error('Deferred steps applied more than once')
      key('ArrowRight');await sleep(40)
      if(volume()!==initial+10||bars()!==30)throw Error('Further small pan filled the viewport')
      key('ArrowLeft');await sleep(40)
      if(volume()!==initial+10)throw Error('Older reversal jumped at natural publication floor')
      document.body.dataset.probe=JSON.stringify({initial,after:volume(),requests:requests.length,bars:bars()})
    }else{
      const n=requests.length,network=allRequests.length
      get('button[aria-label="Zoom out"]').click()
      await until(()=>heldSignal.aborted,'zoom must abort held newer transport')
      await until(()=>!get('.mc-history-loading'),'loading status stuck after zoom cancellation without a replacement request')
      // Do not release the response, dispatch more inputs, or force a render.
      await sleep(300)
      if(volume()!==initial||bars()!==86)throw Error('Small zoom moved anchor or changed the wrong count')
      if(requests.length!==n||allRequests.length!==network)throw Error('Cancellation dispatched another request')
      if(get('.mc-warning'))throw Error('Cancellation became a request failure')
      document.body.dataset.probe=JSON.stringify({aborted:heldSignal.aborted,loading:!!get('.mc-history-loading'),initial,after:volume(),requests:requests.length,extraRequests:requests.length-n,bars:bars()})
    }
    document.body.dataset.result='pass'
  }catch(e){document.body.dataset.result=e.message}
}

async function nativeButtons(file, dir) {
  const sleep=n=>new Promise(resolve=>setTimeout(resolve,n))
  const profile=join(dir,'profile-native')
  const chrome=spawn(process.env.CHROME_BIN||'chromium',['--headless','--no-sandbox','--disable-dev-shm-usage','--disable-gpu','--disable-background-networking','--disable-background-timer-throttling','--remote-debugging-port=0',`--user-data-dir=${profile}`,pathToFileURL(file).href],{stdio:'ignore'})
  let ws
  try {
    let target
    for(let i=0;i<100&&!target;i++) {
      try {
        const port=(await readFile(join(profile,'DevToolsActivePort'),'utf8')).split('\n')[0]
        target=(await(await fetch(`http://127.0.0.1:${port}/json/list`)).json()).find(p=>p.type==='page')
      }catch{ /* Chrome is starting. */ }
      if(!target)await sleep(50)
    }
    assert.ok(target,'native keyboard Chrome target')
    ws=new WebSocket(target.webSocketDebuggerUrl)
    await new Promise((resolve,reject)=>{ws.addEventListener('open',resolve,{once:true});ws.addEventListener('error',reject,{once:true})})
    let id=0
    const pending=new Map()
    ws.addEventListener('message',event=>{
      const message=JSON.parse(event.data),entry=pending.get(message.id)
      if(!entry)return
      pending.delete(message.id)
      if(message.error)entry.reject(Error(message.error.message));else entry.resolve(message.result)
    })
    const send=(method,params={})=>new Promise((resolve,reject)=>{pending.set(++id,{resolve,reject});ws.send(JSON.stringify({id,method,params}))})
    const evaluate=async expression=>{
      const r=await send('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true})
      if(r.exceptionDetails)throw Error(JSON.stringify(r.exceptionDetails))
      return r.result.value
    }
    const until=async(expression,label)=>{for(let i=0;i<200;i++){if(await evaluate(expression))return;await sleep(20)}throw Error(`${label}: ${JSON.stringify(await evaluate(`({read:document.querySelector('.mc-readout')?.textContent,focus:document.activeElement?.outerHTML,requests:window.continuousRequests})`))}`)}
    await send('Page.bringToFront')
    await until(`document.body?.dataset.ready==='1'`,'native keyboard fixture')
    const volume=()=>evaluate(`Number(document.querySelector('.mc-readout').textContent.match(/V ([0-9,]+)/)[1].replaceAll(',',''))`)
    const before=await volume()
    const focus=label=>evaluate(`[...document.querySelectorAll('button')].find(b=>b.textContent===${JSON.stringify(label)}).focus()`)
    await focus('Older')
    await send('Input.dispatchKeyEvent',{type:'keyDown',key:' ',code:'Space',windowsVirtualKeyCode:32})
    await send('Input.dispatchKeyEvent',{type:'keyUp',key:' ',code:'Space',windowsVirtualKeyCode:32})
    await until(`Number(document.querySelector('.mc-readout').textContent.match(/V ([0-9,]+)/)[1].replaceAll(',',''))===${before-72}`,'Space activates one-window Older')
    await focus('Newer')
    await send('Input.dispatchKeyEvent',{type:'keyDown',key:'Enter',code:'Enter',windowsVirtualKeyCode:13,nativeVirtualKeyCode:13,text:'\r',unmodifiedText:'\r'})
    await send('Input.dispatchKeyEvent',{type:'keyUp',key:'Enter',code:'Enter',windowsVirtualKeyCode:13})
    await until(`Number(document.querySelector('.mc-readout').textContent.match(/V ([0-9,]+)/)[1].replaceAll(',',''))===${before}`,'Enter activates one-window Newer')
    assert.equal(await evaluate('window.continuousRequests.length'),1,'native keyboard movement uses cached data, not a session reset')
    assert.equal(await evaluate(`document.querySelector('.mc-plot').querySelectorAll('rect[opacity=".5"]').length`),72)
  } finally {ws?.close();chrome.kill()}
}

const root=fileURLToPath(new URL('../',import.meta.url))
const entry=fileURLToPath(new URL('./chart-interaction-entry.mjs',import.meta.url))
const result=await build({root,configFile:false,logLevel:'error',define:{'process.env.NODE_ENV':'"production"'},build:{write:false,lib:{entry,name:'ContinuousTest',formats:['iife']}}})
const {output}=Array.isArray(result)?result[0]:result
const dir=await mkdtemp(join(tmpdir(),'stock-continuous-'))
try {
  await writeFile(join(dir,'chart.js'),output.find(f=>f.type==='chunk').code)
  const css=output.find(f=>f.fileName.endsWith('.css')).source
  const selected=process.argv[2]
  assert.ok(!selected||['short','cancel'].includes(selected),'optional scenario must be short or cancel')
  for(const mode of selected?[selected]:['short','cancel']) {
    const correctionFile=join(dir,`correction-${mode}.html`)
    await writeFile(correctionFile,`<!doctype html><style>body{margin:0}main{width:780px;height:480px}${css}</style><main></main><script src="chart.js"></script><script>(${correctionScenario})(${JSON.stringify(mode)})</script>`)
    const correction=await promisify(execFile)(process.env.CHROME_BIN||'chromium',['--headless','--no-sandbox','--disable-dev-shm-usage','--disable-gpu','--disable-background-networking',`--user-data-dir=${dir}/profile-correction-${mode}`,'--virtual-time-budget=15000','--dump-dom',pathToFileURL(correctionFile).href],{maxBuffer:2e6,timeout:60000})
    assert.equal(correction.stdout.match(/data-result="([^"]*)"/)?.[1],'pass',`${mode}: ${correction.stdout.match(/<body[^>]*>/)?.[0]}`)
    console.log(`continuous correction ${mode}: ${correction.stdout.match(/data-probe="([^"]*)"/)?.[1].replaceAll('&quot;','"')}`)
  }
  if(!selected) {
  const file=join(dir,'test.html')
  await writeFile(file,`<!doctype html><style>body{margin:0}main{width:780px;height:480px}${css}</style><main></main><script src="chart.js"></script><script>(${scenario})()</script>`)
  const {stdout}=await promisify(execFile)(process.env.CHROME_BIN||'chromium',['--headless','--no-sandbox','--disable-dev-shm-usage','--disable-gpu','--disable-background-networking',`--user-data-dir=${dir}/profile`,'--virtual-time-budget=15000','--dump-dom',pathToFileURL(file).href],{maxBuffer:2e6,timeout:60000})
  assert.equal(stdout.match(/data-result="([^"]*)"/)?.[1],'pass',stdout.match(/<body[^>]*>/)?.[0])
  console.log(`continuous: 72-bar pan/delay, pointer drag, loaded-only navigation, >5-page travel/reverse at 72 and 1200 bars (${stdout.match(/data-requests="(\d+)"/)?.[1]} bounded queries), warmup and manual scale passed`)
  for(const mode of ['503','timeout','nonprogress','publication','reversal','interval','date','source','stock','HGEN','boundary']) {
    const faultFile=join(dir,`${mode}.html`)
    await writeFile(faultFile,`<!doctype html><style>body{margin:0}main{width:780px;height:480px}${css}</style><main></main><script src="chart.js"></script><script>(${mode==='boundary'?boundaryScenario:faultScenario})(${JSON.stringify(mode)})</script>`)
    const fault=await promisify(execFile)(process.env.CHROME_BIN||'chromium',['--headless','--no-sandbox','--disable-dev-shm-usage','--disable-gpu','--disable-background-networking',`--user-data-dir=${dir}/profile-${mode}`,'--virtual-time-budget=30000','--dump-dom',pathToFileURL(faultFile).href],{maxBuffer:2e6,timeout:60000})
    assert.equal(fault.stdout.match(/data-result="([^"]*)"/)?.[1],'pass',`${mode}: ${fault.stdout.match(/<body[^>]*>/)?.[0]}`)
    console.log(`continuous ${mode}: directional error/retry or stale-generation guard passed`)
  }
  const keyboardFile=join(dir,'keyboard.html')
  await writeFile(keyboardFile,`<!doctype html><style>body{margin:0}main{width:780px;height:480px}${css}</style><main></main><script src="chart.js"></script><script>(${faultScenario})('keyboard')</script>`)
  await nativeButtons(keyboardFile,dir)
  console.log('continuous native keyboard: Space on Older / Enter on Newer move exactly 72 loaded bars, without requests or zoom reset')
  }
} finally { await rm(dir,{recursive:true,force:true,maxRetries:5}) }
