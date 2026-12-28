import { useRef, useState, useSyncExternalStore } from 'react'
import { request } from '../../../shared/api/client'
import type { Order, OrderBook, Portfolio, Stock } from '../../../shared/api/types'
import { useApp } from '../../../shared/lib/appContext'
import { MarketChart } from '../market/chart/MarketChart'
import { Activity, type InvestorTrade } from '../market/Activity'
import { Book } from '../market/Book'
import { useInvestorAccount } from '../investorAccount'
import { Quote } from '../market/MarketHeader'
import { Ticket, type Draft, type Intent } from '../market/Ticket'
import { useMarketFeed } from '../market/useMarketFeed'
import { outcome, sellable } from '../market/orders'
import type { Snapshot } from '../market/feed'
import '../market/terminal.css'

const preference = 'stock-playground.market.symbol'
const breakpoint = '(max-width: 860px)'
const widthQuery = typeof window === 'undefined' ? null : window.matchMedia(breakpoint)
interface WidthSnapshot { mobile:boolean; generation:number }
let widthSnapshot:WidthSnapshot = {mobile:widthQuery?.matches ?? false,generation:0}
const widthSubscribers = new Set<() => void>()
function publishWidthChange() {
  widthSnapshot = {mobile:widthQuery?.matches ?? false,generation:widthSnapshot.generation + 1}
  widthSubscribers.forEach(notify => notify())
}
function subscribeToWidth(notify: () => void) {
  widthSubscribers.add(notify)
  if (widthSubscribers.size === 1) {
    const mobile = widthQuery?.matches ?? false
    if (widthSnapshot.mobile !== mobile) widthSnapshot = {mobile,generation:widthSnapshot.generation + 1}
    widthQuery?.addEventListener('change', publishWidthChange)
  }
  return () => {
    widthSubscribers.delete(notify)
    if (!widthSubscribers.size) widthQuery?.removeEventListener('change', publishWidthChange)
  }
}
function getWidthSnapshot() { return widthSnapshot }
function Instrument({stock,book,cash,shares,ownedShares,ready,busy,submit,currency}: {
  stock:Stock; book:Snapshot<OrderBook>; cash:number|null; shares:number|null; ownedShares:number|null; ready:boolean; busy:boolean; submit:(order:Intent)=>void; currency:string
}) {
  const [draft,setDraft] = useState<Draft>(()=>({side:'Buy',type:'Limit',qty:'1',price:String(stock.currentPrice)}))
  const edit = (patch:Partial<Draft>) => setDraft(d=>({...d,...patch}))
  const {mobile,generation} = useSyncExternalStore(subscribeToWidth,getWidthSnapshot)
  const depth = <Book key="book" book={book} currency={currency} choose={price=>edit({price:String(price),type:'Limit'})}/>
  const chart = <div key="chart" className="mt-chart-host"><MarketChart stockId={stock.id} symbol={stock.symbol} companyName={stock.companyName} currencySymbol={currency}/></div>
  return <div className="mt-grid">{mobile ? [chart,depth] : [depth,chart]}
    <Ticket {...{stock,cash,shares,ownedShares,ready,busy,submit,currency,draft,edit,mobile,generation}}/></div>
}
export default function MarketPage() {
  const {currency,refreshUser} = useApp(), stocks = useMarketFeed<Stock[]>('/market/stocks')
  const [symbol,setSymbol] = useState(()=>{try{return localStorage.getItem(preference)}catch{return null}})
  const stock = stocks.data?.find(s=>s.symbol===symbol) ?? stocks.data?.[0]
  const book = useMarketFeed<OrderBook>(stock ? `/market/stocks/${stock.id}/orderbook` : null)
  const account = useInvestorAccount(), portfolio = useMarketFeed<Portfolio>('/investor/portfolio')
  const open = useMarketFeed<Order[]>('/investor/orders/open'), orders = useMarketFeed<Order[]>('/investor/orders'), trades = useMarketFeed<InvestorTrade[]>('/investor/trades')
  const lock = useRef(false), [busy,setBusy] = useState(false), [message,setMessage] = useState('')
  async function mutate(path:string, intent?:Intent) {
    if (lock.current) return
    lock.current = true; setBusy(true);setMessage(intent?'Submitting order…':'Cancelling order…')
    try {
      const options = {method:'POST', body:intent, signal:AbortSignal.timeout(20000)}
      if (intent) {
        const { order, message } = await request<{order:Order; message:string}>(path,options)
        setMessage(order.type === 'Market' && order.status === 'Cancelled'
          ? `#${order.id} ${order.symbol} · ${message}` : outcome(order))
      } else {
        setMessage(outcome(await request<Order>(path,options)))
      }
    } catch {
      // Even a 400 can follow a persisted order. Never replay a mutation.
      setMessage('Outcome unknown. Check Open Orders, Order History and Trade History before taking further action. No automatic retry.')
    } finally {
      for (const feed of [stocks,book,account,portfolio,open,orders,trades]) feed.refresh()
      void refreshUser()
      lock.current=false;setBusy(false)
    }
  }
  function select(s:Stock) {setSymbol(s.symbol);try{localStorage.setItem(preference,s.symbol)}catch{/* storage can be disabled */}}
  const staleAccount = account.stale || portfolio.stale || open.stale
  return <div className="market-terminal scheme-light min-h-full tabular-nums">
    <h1 className="sr-only">Investor market terminal</h1>
    {stocks.stale && <p role="status" className="mt-notice">Quotes stale · {stocks.error || 'Refreshing…'}</p>}
    {staleAccount && <p role="status" className="mt-notice">Account data stale · {account.error || portfolio.error || open.error || 'Refreshing…'}</p>}
    {message && <p role="status" className="mt-notice">{message}</p>}
    {stock ? <><Quote stock={stock} stocks={stocks.data!} select={select}/><Instrument key={stock.id} stock={stock} book={book} cash={account.data?.walletBalance ?? null} shares={portfolio.data && open.data ? sellable(stock.id,portfolio.data.holdings,open.data) : null}
      ownedShares={portfolio.data ? portfolio.data.holdings.find(h=>h.stockId===stock.id)?.quantity ?? 0 : null}
      ready={!!(account.data && portfolio.data && open.data) && !staleAccount && !stocks.stale} busy={busy} submit={order=>void mutate('/investor/orders',order)} currency={currency.symbol}/></> : <p className="mt-notice">{stocks.error ? 'Quotes unavailable.' : stocks.data ? 'No listed instruments.' : 'Loading instruments…'}</p>}
    <Activity {...{open,orders,trades,portfolio,busy}} currency={currency.symbol} cancel={id=>void mutate(`/investor/orders/${id}/cancel`)}/>
    <footer className="mt-footer">Virtual exchange <span>Stock Playground / Market terminal</span></footer>
  </div>
}
