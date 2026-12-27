// Run with `npm run test:market-browser` (or after `npm run build`: `node tests/market-browser.mjs`).
// Serves only the local build and synthetic account data; no upstream proxy or exchange.
import assert from 'node:assert/strict'
import { createServer } from 'node:http'
import { readFile, mkdtemp, rm } from 'node:fs/promises'
import { join } from 'node:path'
import { pathToFileURL } from 'node:url'
import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { chromium } from 'playwright'

async function scenario(mobile) {
  const wait = async fn => {for(let i=0;i<100;i++){const value=fn();if(value)return value;await new Promise(r=>setTimeout(r,40))}throw Error(`Missing ${fn}`)}
  const ticket = () => document.querySelector('dialog[open] .mt-form') ?? document.querySelector('.mt-ticket .mt-form')
  const button = (text, scope = document) => {
    const root = typeof scope === 'function' ? scope() : scope
    return root ? [...root.querySelectorAll('button')].find(b=>b.textContent===text && !b.disabled && b.getBoundingClientRect().width) : undefined
  }
  const click = async (text, scope) => (await wait(()=>button(text, scope))).click()
  const orderType = async text => {
    const types = () => ticket()?.querySelector('.mt-types')
    await click(text, types)
    await wait(() => [...(types()?.querySelectorAll('button') ?? [])]
      .some(b => b.textContent === text && b.getAttribute('aria-pressed') === 'true'))
  }
  const check = (v,m) => {if(!v)throw Error(m)}
  try {
    await wait(()=>document.querySelector('[aria-label="Search stocks, selected TEST"]'))
    check(!document.querySelector('aside'),'investor sidebar rendered')
    const issues=[]
    const expect=(value,message)=>{if(!value)issues.push(message)}
    const chart=document.querySelector('.mt-chart-host'), book=document.querySelector('.mt-book')
    const style = selector => getComputedStyle(document.querySelector(selector))
    const white = 'rgb(255, 255, 255)'
    expect(style('.market-terminal').backgroundColor === 'rgb(243, 246, 245)', 'market canvas not Task Desk gray')
    for (const selector of ['.mt-book', '.market-chart', '.mt-activity', mobile ? '.mt-dock' : '.mt-ticket']) {
      expect(style(selector).backgroundColor === white, `${selector} not white`)
      const expectedBorder = selector === '.market-chart' ? 'rgb(229, 231, 235)' : 'rgb(203, 216, 215)'
      expect(style(selector).borderTopColor === expectedBorder, `${selector} missing its current panel border`)
    }
    expect(chart.querySelector('h2')?.textContent==='Fixture Company','chart missing company title')
    const pane = chart.querySelector('.market-chart')
    const footerButtons=[...(chart.querySelectorAll('.mc-footer button')??[])]
    expect(Boolean(pane) && footerButtons.length>=8, `chart footer controls missing at ${innerWidth}px`)
    for(const control of footerButtons){
      const label=control.getAttribute('aria-label')||control.textContent||'unlabelled'
      control.scrollIntoView({block:'center',inline:'nearest'})
      const bounds=pane?.getBoundingClientRect()
      const r=control.getBoundingClientRect()
      const inside=Boolean(bounds) && r.width>0 && r.height>0 && r.left>=bounds.left-.5 && r.right<=bounds.right+.5 && r.top>=bounds.top-.5 && r.bottom<=bounds.bottom+.5
      expect(inside, `footer control clipped at ${innerWidth}px: ${label}`)
      const hit=inside?document.elementFromPoint(r.left+r.width/2,r.top+r.height/2):null
      const hitDescription=hit?`${hit.tagName.toLowerCase()}${hit.className?`.${String(hit.className).trim().replace(/\s+/g,'.')}`:''}`:'none'
      expect(Boolean(hit) && (hit===control || control.contains(hit)), `footer control not hit-testable at ${innerWidth}px: ${label} (hit ${hitDescription}, control ${r.width.toFixed(1)}x${r.height.toFixed(1)} at ${r.left.toFixed(1)},${r.top.toFixed(1)})`)
      expect(control.tabIndex>=0 && Boolean(label.trim()), `footer control not accessible at ${innerWidth}px: ${label}`)
    }
    if(innerWidth<=860)expect(Boolean(chart.compareDocumentPosition(book)&Node.DOCUMENT_POSITION_FOLLOWING),'mobile DOM should place chart before book')
    if(innerWidth<=1100)expect(chart.getBoundingClientRect().top<book.getBoundingClientRect().top,'tablet/mobile chart should visually precede the book')
    else expect(book.getBoundingClientRect().right<=chart.getBoundingClientRect().left,'wide desktop book no longer on left')
    if(!mobile){
      const ticket=document.querySelector('.mt-ticket')
      expect([...ticket.querySelectorAll('input,button,b')].every(el=>el.getBoundingClientRect().right<=ticket.getBoundingClientRect().right),'clipped ticket controls')
    }
    expect(document.documentElement.scrollWidth<=document.documentElement.clientWidth,'document overflow')
    const picker = document.querySelector('[aria-label="Search stocks, selected TEST"]');picker.focus();picker.click()
    const search = await wait(()=>document.querySelector('[aria-label="Search symbol or company"]'))
    expect(style('dialog[open]').backgroundColor === white, 'dark instrument picker')
    check(document.activeElement===search, 'search not focused')
    const searchDialog=search.closest('dialog');searchDialog.dispatchEvent(new Event('cancel',{cancelable:true}));await wait(()=>!searchDialog.open);check(document.activeElement===picker,'search focus not restored')
    picker.click();await click('ALT Other Fixture');await wait(()=>document.querySelector('[aria-label="Search stocks, selected ALT"]'));check(localStorage.getItem('stock-playground.market.symbol')==='ALT','selection not remembered')
    document.querySelector('[aria-label="Search stocks, selected ALT"]').click();await click('TEST Fixture Company');await wait(()=>document.querySelector('[aria-label="Search stocks, selected TEST"]'))
    if(mobile)await click('Show depth')
    const level=await wait(()=>document.querySelector('[aria-label="Set limit price to 11, ask, 4 shares"]'));level.click()
    if(mobile){check(!document.querySelector('dialog[open]'),'quote selection opened the ticket sheet without explicit Buy/Sell activation');await click('Buy')}
    const input=await wait(()=>document.querySelector('input[aria-label="Limit price"]'));check(input.value==='11','depth price draft was not preserved')
    if(mobile){await click('×');await click('Hide depth');await click('Sell')}else await click('Sell')
    await click('100%', ticket)
    const qty=await wait(()=>document.querySelector('input[aria-label="Quantity"]'))
    check(qty.value==='7','available shares failed')
    await orderType('Market');await wait(()=>button('Review sell order →', ticket));check(!!button('Review sell order →', ticket),'fractional quote blocked market sell')
    await click('Review sell order →', ticket);check(window.writes.length===0,'review submitted')
    await click('Back to ticket', ticket);check(window.writes.length===0,'back submitted')
    await click('Review sell order →', ticket);const confirm=await wait(()=>button('Confirm sell order', ticket));confirm.click();confirm.click()
    await wait(()=>document.body.textContent.includes('2 of 7 filled. 5 cancelled: no more eligible buyers within the 5% price limit.'))
    check(window.writes.length===1 && window.writes[0].type==='Market' && window.writes[0].quantity===7,'duplicate/wrong submit')
    const cachedCash=()=>JSON.parse(localStorage.getItem('stock_playground_user'))?.walletBalance
    const displayedCash=()=>document.querySelector('.mt-wallet b')?.textContent
    expect(displayedCash()==='Rs. 1,010.00' && cachedCash()===1010,'cash stale after order')
    if(mobile)await click('Sell')
    await click('Review sell order →', ticket);await click('Confirm sell order', ticket)
    await wait(()=>!document.body.textContent.includes('Submitting order…'))
    expect(/Outcome unknown.*Order History.*No automatic retry/i.test(document.body.textContent),'400 misreported as rejection')
    expect(displayedCash()==='Rs. 1,020.00' && cachedCash()===1020,'cash stale after 400')
    const cancel=await wait(()=>document.querySelector('[aria-label="Cancel order 1"]'));cancel.click();await click('Confirm cancellation');await wait(()=>document.body.textContent.includes('Outcome unknown.'));check(window.cancels===1,'cancel retried')
    await wait(()=>window.pendingUsers.length===1 && displayedCash()==='Rs. 1,030.00')
    cancel.click();await click('Confirm cancellation');await wait(()=>document.body.textContent.includes('#1 TEST · Cancelled'))
    await wait(()=>window.pendingUsers.length===2 && displayedCash()==='Rs. 1,040.00')
    window.pendingUsers[1]()
    await wait(()=>cachedCash()===1040)
    window.pendingUsers[0]()
    await new Promise(resolve=>setTimeout(resolve,40))
    expect(cachedCash()===1040 && document.querySelector('.mt-avatar').textContent==='FI','older refresh overwrote shared wallet or profile')
    if(mobile)await click('Sell')
    await click('Review sell order →', ticket);await click('Confirm sell order', ticket)
    await wait(()=>document.body.textContent.includes('Account data stale'))
    expect(document.body.textContent.includes('2 of 7 filled') && !!localStorage.getItem('stock_playground_token') && cachedCash()===1040 && displayedCash()==='Rs. 1,040.00','503 lost confirmed order, session or last known cash')
    expect(window.writes.length===3 && window.cancels===2,'unexpected mutation retry')
    await click('Trade History');await wait(()=>document.body.textContent.includes('No trade history yet.'));await click('Holdings');await wait(()=>document.body.textContent.includes('Average cost'))
    // An actual expired session must still sign out, unlike a failed read.
    await click('Open Orders1');(await wait(()=>document.querySelector('[aria-label="Cancel order 1"]'))).click()
    await click('Confirm cancellation');await wait(()=>!localStorage.getItem('stock_playground_token'))
    check(localStorage.getItem('stock_playground_user')===null,'401 left a cached user')
    check(!issues.length,issues.join('; '))
    parent.document.body.dataset.result='pass'
  } catch(e){parent.document.body.dataset.result=e.message}
}
function fixtures() {
  const user={id:1,fullName:'Fixture Investor',email:'fixture@example.invalid',role:'Investor',walletBalance:1000}
  localStorage.setItem('stock_playground_token','isolated-fixture');localStorage.setItem('stock_playground_user',JSON.stringify(user))
  const stock={id:1,symbol:'TEST',companyName:'Fixture Company',previousClose:9,currentPrice:10.125,changePercent:11.11,dayHigh:10,dayLow:9,volumeToday:2}
  const order={id:1,stockId:1,symbol:'TEST',side:'Sell',type:'Limit',status:'PartiallyFilled',quantity:5,filledQuantity:2,limitPrice:10,createdAt:'2026-02-01T20:00:00Z'}
  window.writes=[];window.cancels=0;window.pendingUsers=[]
  window.fetch=async (url,options={})=>{
    const path=new URL(url,location.href).pathname.replace(/^\/api/,'');let data
    if(options.method==='POST' && path==='/investor/orders/1/cancel'){
      window.cancels++;user.walletBalance+=10
      if(window.cancels===1)throw TypeError('Fixture connection lost')
      return Response.json({...order,status:'Cancelled'})
    }
    if(path==='/auth/me' && window.cancels===3)return new Response('Unauthorized',{status:401})
    if(path==='/auth/me' && window.writes.length===3)return new Response('Service unavailable',{status:503})
    // Hold only the shared refresh; the independently polled Market feed has a timeout signal.
    if(path==='/auth/me' && !options.signal && [1,2].includes(window.cancels)){
      const snapshot=Response.json({...user,fullName:window.cancels===1?'Older Snapshot':user.fullName})
      return new Promise(resolve=>window.pendingUsers.push(()=>resolve(snapshot)))
    }
    if(options.method==='POST' && path==='/investor/orders'){
      const submitted=JSON.parse(options.body);window.writes.push(submitted);user.walletBalance+=10
      if(window.writes.length===2)return Response.json({message:'Matching failed'}, {status:400})
      data={order:{...order,...submitted,id:2,status:'Cancelled'},message:'2 of 7 filled. 5 cancelled: no more eligible buyers within the 5% price limit.'}
    }
    else data={'/market/stocks':[stock,{...stock,id:2,symbol:'ALT',companyName:'Other Fixture'}],'/investor/orders/open':[order],'/investor/orders':[order],'/investor/trades':[], '/auth/me':user,'/market/settings':{code:'NPR',symbol:'Rs.'},'/investor/wallet':{balance:1000},'/investor/portfolio':{holdings:[{stockId:1,quantity:10,symbol:'TEST',averageBuyPrice:9,currentPrice:10,currentValue:100}]},'/market/stocks/1/orderbook':{stockId:1,symbol:'TEST',currentPrice:10,buys:[{price:9,quantity:5}],sells:[{price:11,quantity:4}]},'/market/stocks/1/candles':[],'/market/news':[]}[path]
    return Response.json(data??null,{status:data==null?404:200})
  }
}
const root=process.env.MARKET_DIST ? pathToFileURL(join(process.env.MARKET_DIST,'/')) : new URL('../dist/',import.meta.url), chrome=process.env.CHROME_BIN || chromium.executablePath()
const scratchRoot = process.env.TMPDIR ?? process.cwd()
const failures=[]
for(const width of [1440,1024,861,390,320]){
  const mobile=width<=860
  const server=createServer(async(req,res)=>{
    const path=new URL(req.url,'http://localhost').pathname
    // Headless Chrome can clamp its window to a minimum width. The frame gives
    // the app an exact CSS viewport (including a normal vertical scrollbar).
    if(path==='/viewport'){res.setHeader('content-type','text/html');res.end(`<iframe style="border:0;width:${width}px;height:${width===320?640:844}px" src="/investor/market"></iframe>`);return}
    try{if(path==='/investor/market'){const html=await readFile(new URL('index.html',root),'utf8');res.setHeader('content-type','text/html');res.end(html.replace('<head>',`<head><script>(${fixtures})();addEventListener('load',()=>(${scenario})(${mobile}))</script>`))}
    else if(/^\/assets\/[\w.-]+$/.test(path)){res.setHeader('content-type',path.endsWith('.css')?'text/css':'text/javascript');res.end(await readFile(new URL(path.slice(1),root)))}else{res.writeHead(404);res.end()}}catch{res.writeHead(500);res.end()}
  }).listen(0,'127.0.0.1');await once(server,'listening')
  const profile=await mkdtemp(join(scratchRoot,'stock-market-test-'))
  try {
    const attempt = spawn(chrome,['--no-sandbox','--disable-gpu','--disable-background-networking','--disable-dev-shm-usage','--no-first-run','--headless',`--user-data-dir=${profile}`,`--window-size=${width},${width===320?640:844}`,'--virtual-time-budget=12000','--dump-dom',`http://127.0.0.1:${server.address().port}/viewport`],{stdio:['ignore','pipe','ignore'],timeout:60000})
    let dom='';attempt.stdout.on('data',d=>dom+=d);await once(attempt,'close')
    const result=dom.match(/<body[^>]*data-result="([^"]*)"/)?.[1];console.log(`${width}px: ${result}`)
    if(result!=='pass')failures.push({width,result})
  }finally{server.close();await rm(profile,{recursive:true,force:true,maxRetries:5})}
}
assert.deepEqual(failures,[])
