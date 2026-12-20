import { useState } from 'react'
import type { Order, Stock } from '../../../shared/api/types'
import { money } from '../../../shared/lib/format'
import { Dialog } from './Dialog'
import { capacity, invalidOrder } from './orders'

export type Intent = Pick<Order,'stockId'|'side'|'type'|'quantity'|'limitPrice'>
export interface Draft { side: Order['side']; type: Order['type']; qty: string; price: string }
interface Props {
  stock: Stock; currency: string; cash:number|null; shares:number|null; ready:boolean; busy:boolean; mobile:boolean
  draft:Draft; edit:(patch:Partial<Draft>)=>void; sheet:boolean; showSheet:(v:boolean)=>void; submit:(order:Intent)=>void
}
export function Ticket({stock,currency,cash,shares,ready,busy,draft,edit,sheet,showSheet,submit,mobile}:Props) {
  const [review,setReview] = useState(false)
  const {side,type,qty,price} = draft, unit = type === 'Market' ? stock.currentPrice : Number(price), quantity = Number(qty)
  const max = capacity(side,cash ?? 0,shares ?? 0,unit), error = !ready ? 'Waiting for current account and quote data.' : invalidOrder(quantity,unit,max,type)
  const total = Number.isFinite(quantity*unit) && quantity>0 && unit>0 ? money(quantity*unit,currency) : '—'
  function size(percent:number) { edit({qty:String(Math.floor(max * percent / 100))}) }
  function close() {setReview(false);showSheet(false)}
  const form = <div className="mt-form"><div className="mt-sides">{(['Buy','Sell'] as const).map(s=><button key={s} className={`mt-${s.toLowerCase()}`} aria-pressed={side===s} onClick={()=>edit({side:s})}>{s}</button>)}</div>
    <div className="mt-types">{(['Limit','Market'] as const).map(t=><button key={t} aria-pressed={type===t} onClick={()=>edit({type:t})}>{t}</button>)}</div>
    <div className="mt-pair"><small>Available {side==='Buy'?'cash':'shares'}</small><b>{side==='Buy' ? cash==null?'—':money(cash,currency) : shares==null?'—':`${shares} shares`}</b></div>
    {type==='Limit' ? <label>Limit price<div className="mt-input"><input aria-label="Limit price" type="number" step="0.01" min="0.01" value={price} onChange={e=>edit({price:e.target.value})}/><small>{currency}</small></div></label> : <p className="mt-note">Market orders use available depth. Price and fill are not guaranteed; unfilled shares do not rest.</p>}
    <label htmlFor="mt-quantity">Quantity</label><div className="mt-input"><input id="mt-quantity" aria-label="Quantity" type="number" min="1" step="1" value={qty} onChange={e=>edit({qty:e.target.value})}/><button aria-label="Decrease quantity" onClick={()=>edit({qty:String(Math.max(1,Math.floor(quantity)-1))})}>−</button><button aria-label="Increase quantity" onClick={()=>edit({qty:String(Math.max(1,Math.floor(quantity)+1))})}>+</button></div>
    <input aria-label="Percentage of available capacity" type="range" min="0" max="100" disabled={!ready || !max} value={max?Math.min(100,Math.max(0,quantity/max*100)):0} onChange={e=>size(Number(e.target.value))}/>
    <div className="mt-percent">{[25,50,75,100].map(p=><button disabled={!ready} key={p} onClick={()=>size(p)}>{p}%</button>)}</div>
    <div className="mt-pair mt-estimate"><small>Estimated value</small><b>{total}</b></div>
    {error && <small role="status">{error}</small>}<button className={`mt-action mt-${side.toLowerCase()}`} disabled={!!error || busy} onClick={()=>setReview(true)}>Review {side.toLowerCase()} order →</button></div>
  const confirmation = <div className="mt-form"><h3>{side} {quantity} {stock.symbol}</h3><div className="mt-pair"><small>Order type</small><b>{type}</b></div><div className="mt-pair"><small>{type==='Market'?'Last quote':'Limit price'}</small><b>{money(unit,currency)}</b></div><div className="mt-pair"><small>Estimated value</small><b>{total}</b></div>{type==='Market' && <p>Execution price may differ. The order can fill partly or not at all.</p>}
    {error && <p role="alert">{error}</p>}<button onClick={()=>setReview(false)}>Back to ticket</button><button className={`mt-action mt-${side.toLowerCase()}`} disabled={!!error || busy} onClick={()=>{submit({stockId:stock.id,side,type,quantity,limitPrice:type==='Market'?0:unit});close()}}>Confirm {side.toLowerCase()} order</button></div>
  return <>{mobile ? <div className="mt-dock">{(['Buy','Sell'] as const).map(s=><button key={s} className={`mt-action mt-${s.toLowerCase()}`} onClick={()=>{edit({side:s});showSheet(true)}}>{s}</button>)}</div> : <section className="mt-panel mt-ticket"><header className="mt-heading"><h2>Order ticket</h2><span className="mt-tag">Virtual</span></header>{form}</section>}
    {(review || (mobile && sheet)) && <Dialog sheet={mobile} title={review?'Review order':'Order ticket'} close={close}>{review ? confirmation : form}</Dialog>}</>
}
