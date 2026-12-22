import test from 'node:test'
import assert from 'node:assert/strict'
import { SyntheticHistory, beforeEndOfDay, warmup } from '../src/features/investor/market/chart/history.ts'

const step = 60_000, base = Date.parse('2024-03-01T00:00:00Z')
const iso = i => new Date(base + i * step).toISOString()
const tick = () => new Promise(resolve => setImmediate(resolve))
const row = i => ({ startedAt: iso(i), open:i, high:i+2, low:i-1, close:i+1, volume:i })
function fixture(before, { floor = 0, end = 10000, version = 'v1' } = {}) {
  const top = Math.ceil(Math.min(end, before ? (Date.parse(before)-base)/step : end))
  const from = Math.max(Math.floor(floor), top-300)
  const candles = Array.from({length:Math.max(0,top-from)},(_,i)=>row(from+i))
  return { source:'Synthetic demo history', version, startUtc:iso(floor), endUtc:iso(end), listedAt:iso(end-100), candles,
    nextBefore:from>Math.floor(floor) ? iso(from) : null }
}
function rig(options = {}) {
  const calls = [], states = []
  const history = new SyntheticHistory(60, (before, signal) => {
    calls.push({before,signal})
    return options.load ? options.load(before,signal,calls.length) : Promise.resolve(fixture(before,options))
  }, state => { states.push(state); if (state.page) assert.ok(state.page.candles.length<=1500) }, options.timeout ?? 8000)
  return {history,calls,states}
}
function assertCache(h, count) {
  const p=h.snapshot.page, times=p.candles.map(c=>Date.parse(c.startedAt))
  assert.ok(times.length<=1500)
  assert.equal(new Set(times).size,times.length)
  for(let i=1;i<times.length;i++) assert.equal(times[i]-times[i-1],step)
  const anchor=Date.parse(h.snapshot.anchor), index=times.indexOf(anchor)
  assert.ok(index>=0,'real retained timestamp anchor')
  const visibleStart=Math.max(warmup(p),index-count+1)
  assert.equal(index-visibleStart+1,count,'all visible bars protected')
  if(visibleStart>0) assert.ok(visibleStart>=60,'preceding indicator closes protected')
}

test('72-bar edge prefetch is explicit, clamped demand bounded and prepend alone pins the anchor', async t => {
  let release
  const r=rig({load:(before,signal,n)=>n===2 ? new Promise(resolve=>{release=()=>resolve(fixture(before))}) : Promise.resolve(fixture(before))})
  t.after(()=>r.history.dispose())
  r.history.start(null); await tick(); await tick()
  await tick(); assert.equal(r.calls.length,1,'no mount/render auto walk')
  r.history.pan(-71); await tick()
  assert.equal(r.calls.length,1,'loaded movement is not network demand')
  r.history.pan(-72); await tick(); assert.equal(r.calls.length,1)
  r.history.pan(-1); await tick(); assert.equal(r.calls.length,2,'equality at 24-bar margin prefetches')
  const pinned=r.history.snapshot.anchor
  release(); await tick(); await tick()
  assert.equal(r.history.snapshot.anchor,pinned,'prefetch must not move timestamp')
  assertCache(r.history,72)
})

for (const count of [72,1200]) test(`travel beyond five pages and reverse reloads evictions at ${count} bars`, async t=>{
  const {history:h,calls}=rig(); t.after(()=>h.dispose())
  h.start(null); await tick(); h.setCount(count); await tick(); await tick()
  const initial=h.snapshot.anchor
  for(let i=0;i<Math.ceil(2400/count);i++) {
    const before=Date.parse(h.snapshot.anchor)
    h.pan(-count); await tick(); await tick()
    assert.equal(Date.parse(h.snapshot.anchor),before-count*step,'exact one-window movement after load')
    assertCache(h,count)
  }
  assert.ok(calls.length>5,'not a five-page traversal ceiling')
  const afterLeft=calls.length
  for(let i=0;i<Math.ceil(2400/count);i++) {
    const before=Date.parse(h.snapshot.anchor)
    h.pan(count); await tick(); await tick()
    assert.equal(Date.parse(h.snapshot.anchor),before+count*step,'reverse has no gaps or anchor jump')
    assertCache(h,count)
  }
  assert.equal(h.snapshot.anchor,initial)
  assert.ok(calls.length>afterLeft,'newer evicted region reloaded')
  assert.ok(calls.filter(c=>c.before).every(c=>Date.parse(c.before)<=Date.parse(h.snapshot.page.endUtc)))
})

test('NPT jump is not a newer ceiling; partial publication floor/end bound requests', async t=>{
  const {history:h,calls}=rig({floor:0.25,end:530.5}); t.after(()=>h.dispose())
  const jump=beforeEndOfDay('2024-03-01',iso(530.5))
  assert.equal(jump,iso(530.5))
  h.start(iso(180)); await tick()
  const initial=h.snapshot.anchor
  h.pan(-1200); await tick(); await tick(); h.pan(-1200); await tick()
  assert.equal(h.snapshot.anchor,iso(71),'viewport starts at partial first bucket')
  const n=calls.length
  h.pan(-72); await tick(); assert.equal(calls.length,n,'true floor does not request')
  for(let i=0;i<10;i++){h.pan(72);await tick();await tick()}
  assert.equal(h.snapshot.anchor,iso(530),'partial final publication bucket reachable past date entry')
  assert.notEqual(h.snapshot.anchor,initial)
  const n2=calls.length; h.pan(72);await tick();assert.equal(calls.length,n2)
})

for(const kind of ['503','timeout','empty','duplicate','gap','publication']) test(`${kind} latches, retains plot and retries only exact query`,async t=>{
  let mode=kind
  const r=rig({timeout:15,load:async (before,signal,n)=>{
    if(n===1 || mode==='ready')return fixture(before)
    if(mode==='503')throw Error('HTTP 503')
    if(mode==='timeout')return new Promise(()=>{})
    if(mode==='empty')return {...fixture(before),candles:[],nextBefore:null}
    if(mode==='duplicate')return fixture(null)
    if(mode==='gap')return fixture(iso((Date.parse(before)-base)/step-1))
    return fixture(before,{version:'v2'})
  }})
  t.after(()=>r.history.dispose())
  const h=r.history; h.start(null);await tick();h.pan(-72);h.pan(-72);h.pan(-72);await tick()
  if(kind==='timeout')await new Promise(resolve=>setTimeout(resolve,25))
  await tick()
  assert.ok(h.snapshot.failure,kind)
  const page=h.snapshot.page,anchor=h.snapshot.anchor,n=r.calls.length,failed=r.calls.at(-1).before
  for(let i=0;i<10;i++)h.pan(-5)
  await tick();assert.equal(r.calls.length,n,'no repeated-input retry storm')
  assert.equal(h.snapshot.page,page,'failed response does not mutate cached series')
  mode='ready'; h.retry();await tick();await tick()
  if(kind==='publication') { assert.equal(r.calls.length,n,'publication change requires reload');return }
  assert.equal(r.calls[n].before,failed,'exact failed query')
  assert.equal(h.snapshot.failure,null)
  assert.ok(Date.parse(h.snapshot.anchor)<=Date.parse(anchor),'only requested pending older movement applies')
})

test('reversal aborts obsolete request and cancels all clamped movement, including late success',async t=>{
  let release
  const r=rig({load:(before,signal,n)=>n===2?new Promise(resolve=>{release=()=>resolve(fixture(before))}):Promise.resolve(fixture(before))})
  t.after(()=>r.history.dispose())
  const h=r.history;h.start(null);await tick()
  for(let i=0;i<40;i++)h.pan(-5)
  await tick();assert.equal(r.calls.length,2)
  for(let i=0;i<100;i++)h.pan(-5)
  h.pan(5);const anchor=h.snapshot.anchor,page=h.snapshot.page
  assert.ok(r.calls[1].signal.aborted)
  release();await tick();await tick()
  assert.equal(h.snapshot.anchor,anchor);assert.equal(h.snapshot.page,page)
  assert.equal(r.calls.length,2)
})

test('disposing a stock/interval/source/date generation rejects late completion',async()=>{
  for(const session of ['stock','interval','source','date']) {
    let release
    const r=rig({load:()=>new Promise(resolve=>{release=()=>resolve(fixture(null))})})
    r.history.start(null);await tick();r.history.dispose();release();await tick()
    assert.equal(r.history.snapshot.page,null,session)
    assert.ok(r.calls[0].signal.aborted,session)
  }
})

test('a large drag consumes loaded steps and bounds only the unconsumed clamped input',async t=>{
  let release
  const {history:h}=rig({load:(before,signal,n)=>n===2?new Promise(resolve=>{release=()=>resolve(fixture(before))}):Promise.resolve(fixture(before))})
  t.after(()=>h.dispose()); h.start(null); await tick()
  h.pan(-145); await tick()
  assert.equal(h.snapshot.anchor,iso(9854),'loaded steps are not truncated to a window')
  h.pan(-10000);await tick();const clamped=Date.parse(h.snapshot.anchor)
  release();await tick();await tick()
  assert.equal(Date.parse(h.snapshot.anchor),clamped-72*step,'only one window of deferred movement applies')
})

test('outward zoom reverses a pending newer request without losing its fixed right edge',async t=>{
  let release
  const {history:h,calls}=rig({load:(before,signal,n)=>n===2?new Promise(resolve=>{release=()=>resolve(fixture(before))}):Promise.resolve(fixture(before))})
  t.after(()=>h.dispose());h.start(iso(5000));await tick()
  h.pan(72);await tick();const pinned=h.snapshot.anchor
  assert.equal(calls.length,2)
  h.setCount(400)
  assert.ok(calls[1].signal.aborted,'opposite-direction request aborted on zoom')
  release();await tick();await tick()
  assert.equal(h.snapshot.anchor,pinned)
  assertCache(h,400)
})

test('small outward zoom publishes newer cancellation without a replacement request',async t=>{
  const {history:h,calls,states}=rig({load:(before,signal,n)=>n===2
    ?new Promise(()=>{})
    :Promise.resolve(fixture(before))})
  t.after(()=>h.dispose());h.start(iso(5000));await tick()
  h.pan(5);await tick()
  const pinned=h.snapshot.anchor,n=states.length
  assert.equal(states.at(-1).loading,'newer')
  h.setCount(86)
  assert.ok(calls[1].signal.aborted,'zoom cancels opposite newer request')
  assert.equal(h.snapshot.anchor,pinned)
  assert.equal(h.snapshot.loading,null)
  assert.ok(states.length>n,'cancellation must notify the rendered consumer')
  assert.equal(states.at(-1).loading,null,'last published loading is cleared')
  await tick();await tick()
  assert.equal(calls.length,2,'enough older data is cached; no replacement request')
  assert.equal(h.snapshot.anchor,pinned)
})

for (const count of [12,72,86,1200]) test(`short date-entry newer steps stay exact at ${count} bars`,async t=>{
  let release
  const options={floor:0.25,end:1000.5}
  const {history:h,calls}=rig({load:(before,signal,n)=>n===2
    ?new Promise(resolve=>{release=()=>resolve(fixture(before,options))})
    :Promise.resolve(fixture(before,options))})
  t.after(()=>h.dispose());h.setCount(count);h.start(iso(20));await tick()
  assert.equal(h.snapshot.page.candles.length,20,'natural short entry includes partial first bucket')
  const initial=h.snapshot.anchor
  h.pan(5);await tick()
  assert.equal(calls.length,2)
  assert.equal(h.snapshot.anchor,initial,'delayed newer data must not move the anchor')
  release();await tick();await tick()
  assert.equal(h.snapshot.anchor,iso(24),'five signed steps must not fill a short viewport')
  assert.equal(h.snapshot.failure,null)
  await tick();assert.equal(h.snapshot.anchor,iso(24),'deferred steps apply only once')
  h.pan(1);await tick();assert.equal(h.snapshot.anchor,iso(25),'further small input is exact')
  h.pan(5);await tick();assert.equal(h.snapshot.anchor,iso(30))
  h.pan(-5);await tick()
  assert.equal(h.snapshot.anchor,iso(count===12?25:30),'older reversal clamps at the visible publication floor, never moves right')
  const pinned=h.snapshot.anchor
  h.setCount(1200);await tick()
  assert.equal(h.snapshot.anchor,pinned,'outward zoom does not fill to the right')
  h.pan(5);await tick()
  assert.equal(Date.parse(h.snapshot.anchor),Date.parse(pinned)+5*step,'newer movement stays exact after zoom')
  const times=h.snapshot.page.candles.map(c=>Date.parse(c.startedAt))
  assert.equal(new Set(times).size,times.length)
  assert.ok(times.every((time,i)=>time===base+i*step),'only real contiguous fixture candles, no padding')
})

test('short entry reversal discards deferred newer steps and ignores its late response',async t=>{
  let release
  const {history:h,calls}=rig({load:(before,signal,n)=>n===2
    ?new Promise(resolve=>{release=()=>resolve(fixture(before))})
    :Promise.resolve(fixture(before))})
  t.after(()=>h.dispose());h.start(iso(20));await tick()
  h.pan(5);await tick();h.pan(-5)
  assert.ok(calls[1].signal.aborted)
  assert.equal(h.snapshot.anchor,iso(19),'older movement cannot pass the natural visible floor')
  release();await tick();assert.equal(h.snapshot.anchor,iso(19),'late newer response is obsolete')
  h.pan(5);await tick();await tick()
  assert.equal(h.snapshot.anchor,iso(24),'reversal canceled old pending input, only the new five steps apply')
})

test('a disposed generation never even dispatches a queued transport',async()=>{
  const r=rig()
  r.history.start(null);r.history.dispose();await tick()
  assert.equal(r.calls.length,0)
})

test('an interior page cannot hide missing warmup behind a null older cursor',async t=>{
  const r=rig({load:async before=>({...fixture(before),nextBefore:null})})
  t.after(()=>r.history.dispose());r.history.start(null);await tick()
  assert.ok(r.history.snapshot.failure,'invalid interior cursor is latched')
  assert.equal(r.history.snapshot.page,null,'invalid initial response is not published to the plot')
})
