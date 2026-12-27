import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import type { Order, Stock } from '../../../shared/api/types'
import { money } from '../../../shared/lib/format'
import { Dialog } from './Dialog'
import { capacity, invalidOrder } from './orders'

export type Intent = Pick<Order,'stockId'|'side'|'type'|'quantity'|'limitPrice'>
export interface Draft { side: Order['side']; type: Order['type']; qty: string; price: string }
interface Props {
  stock: Stock; currency: string; cash:number|null; shares:number|null; ownedShares:number|null; ready:boolean; busy:boolean; mobile:boolean; generation:number
  draft:Draft; edit:(patch:Partial<Draft>)=>void; submit:(order:Intent)=>void
}
export function Ticket({stock,currency,cash,shares,ownedShares,ready,busy,draft,edit,submit,mobile,generation}:Props) {
  const [review,setReview] = useState(false)
  const [sheetOpenedAt,setSheetOpenedAt] = useState<number|null>(null)
  const sheetOpen = mobile && sheetOpenedAt === generation
  const sideActionFocus = useRef<'Buy'|'Sell'|null>(null)
  const reviewRestoreSide = useRef<Order['side']|null>(null)
  const previousReview = useRef(review)
  const previousMobile = useRef(mobile)
  const previousGeneration = useRef(generation)
  useEffect(() => {
    function trackActionFocus(event: FocusEvent) {
      const target = event.target
      const action = target instanceof Element
        ? target.closest<HTMLElement>('.mt-dock [data-ticket-side-action], .mt-ticket [data-ticket-side-action]')
        : null
      const side = action?.dataset.ticketSideAction
      sideActionFocus.current = side === 'Buy' || side === 'Sell' ? side : null
    }
    document.addEventListener('focusin', trackActionFocus, true)
    return () => document.removeEventListener('focusin', trackActionFocus, true)
  }, [])
  useLayoutEffect(() => {
    if (previousGeneration.current === generation) return
    const wasMobile = previousMobile.current
    const wasSheetOpen = sheetOpenedAt === previousGeneration.current
    previousMobile.current = mobile
    previousGeneration.current = generation
    if (review) reviewRestoreSide.current = draft.side
    if (wasMobile && !mobile) {
      if (wasSheetOpen && !review) {
        sideActionFocus.current = draft.side
        document.querySelector<HTMLElement>(`.mt-ticket [data-ticket-side-action="${draft.side}"]`)?.focus()
        return
      }
    }
    if (review) return
    const side = sideActionFocus.current
    sideActionFocus.current = null
    if (!side) return
    document.querySelector<HTMLElement>(`${mobile ? '.mt-dock' : '.mt-ticket'} [data-ticket-side-action="${side}"]`)?.focus()
  }, [mobile, generation, review, sheetOpenedAt, draft.side])
  useLayoutEffect(() => {
    if (previousReview.current && !review && reviewRestoreSide.current) {
      const side = reviewRestoreSide.current
      reviewRestoreSide.current = null
      document.querySelector<HTMLElement>(`${mobile ? '.mt-dock' : '.mt-ticket'} [data-ticket-side-action="${side}"]`)?.focus()
    }
    previousReview.current = review
  }, [review, mobile])
  const {side,type,qty,price} = draft, unit = type === 'Market' ? stock.currentPrice : Number(price), quantity = Number(qty)
  // Quote prices have four stored decimals. Round the buy cap down to whole paisa.
  const reservePrice = type === 'Market' && side === 'Buy'
    ? Math.floor(Math.round(unit * 10_000) * 105 / 10_000) / 100 : unit
  const max = capacity(side,cash ?? 0,shares ?? 0,reservePrice), error = !ready ? 'Waiting for current account and quote data.' : invalidOrder(quantity,unit,max,type)
  const total = Number.isFinite(quantity*unit) && quantity>0 && unit>0 ? money(quantity*unit,currency) : '—'
  function size(percent:number) { edit({qty:String(Math.floor(max * percent / 100))}) }
  function close() {setReview(false);setSheetOpenedAt(null)}
  const form = <div className="mt-form"><div className="mt-sides">{(['Buy','Sell'] as const).map(s=><button key={s} data-ticket-side-action={s} className={`mt-${s.toLowerCase()}`} aria-pressed={side===s} onClick={()=>edit({side:s})}>{s}</button>)}</div>
    <div className="mt-types">{(['Limit','Market'] as const).map(t=><button key={t} aria-pressed={type===t} onClick={()=>edit({type:t})}>{t}</button>)}</div>
    <div className="mt-pair"><small>Shares owned</small><b>{ownedShares==null?'—':`${ownedShares.toLocaleString()} shares`}</b></div>
    <div className="mt-pair"><small>Available {side==='Buy'?'cash':'shares'}</small><b>{side==='Buy' ? cash==null?'—':money(cash,currency) : shares==null?'—':`${shares} shares`}</b></div>
    {type==='Limit' ? <label>Limit price<div className="mt-input"><input aria-label="Limit price" type="number" step="0.01" min="0.01" value={price} onChange={e=>edit({price:e.target.value})}/><small>{currency}</small></div></label> : <p className="mt-note">{side==='Buy' ? 'Cash is held for up to 5% above the last price.' : 'Shares will not sell more than 5% below the last price.'} The exchange checks the price when it receives your order. Unfilled shares do not rest.</p>}
    <label htmlFor="mt-quantity">Quantity</label><div className="mt-input"><input id="mt-quantity" aria-label="Quantity" type="number" min="1" step="1" value={qty} onChange={e=>edit({qty:e.target.value})}/><button aria-label="Decrease quantity" onClick={()=>edit({qty:String(Math.max(1,Math.floor(quantity)-1))})}>−</button><button aria-label="Increase quantity" onClick={()=>edit({qty:String(Math.max(1,Math.floor(quantity)+1))})}>+</button></div>
    <input aria-label="Percentage of available capacity" type="range" min="0" max="100" disabled={!ready || !max} value={max?Math.min(100,Math.max(0,quantity/max*100)):0} onChange={e=>size(Number(e.target.value))}/>
    <div className="mt-percent">{[25,50,75,100].map(p=><button disabled={!ready} key={p} onClick={()=>size(p)}>{p}%</button>)}</div>
    <div className="mt-pair mt-estimate"><small>Estimated value</small><b>{total}</b></div>
    {error && <small role="status">{error}</small>}<button className={`mt-action mt-${side.toLowerCase()}`} disabled={!!error || busy} onClick={()=>setReview(true)}>Review {side.toLowerCase()} order →</button></div>
  const confirmation = <div className="mt-form"><h3>{side} {quantity} {stock.symbol}</h3><div className="mt-pair"><small>Order type</small><b>{type}</b></div><div className="mt-pair"><small>{type==='Market'?'Last quote':'Limit price'}</small><b>{money(unit,currency)}</b></div><div className="mt-pair"><small>Estimated value</small><b>{total}</b></div>{type==='Market' && <p>Execution price may differ. The order can fill partly or not at all.</p>}
    {error && <p role="alert">{error}</p>}<button onClick={()=>setReview(false)}>Back to ticket</button><button className={`mt-action mt-${side.toLowerCase()}`} disabled={!!error || busy} onClick={()=>{submit({stockId:stock.id,side,type,quantity,limitPrice:type==='Market'?0:unit});close()}}>Confirm {side.toLowerCase()} order</button></div>
  return <>{mobile ? <div className="mt-dock">{(['Buy','Sell'] as const).map(s=><button key={s} data-ticket-side-action={s} className={`mt-action mt-${s.toLowerCase()}`} onClick={()=>{edit({side:s});setSheetOpenedAt(generation)}}>{s}</button>)}</div> : <section className="mt-panel mt-ticket"><header className="mt-heading"><h2>Order ticket</h2><span className="mt-tag">Virtual</span></header>{form}</section>}
    {(review || (mobile && sheetOpen)) && <Dialog sheet={mobile} title={review?'Review order':'Order ticket'} close={close}>{review ? confirmation : form}</Dialog>}</>
}
