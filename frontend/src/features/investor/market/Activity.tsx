import { useState } from 'react'
import type { Order, Portfolio, Trade } from '../../../shared/api/types'
import { num } from '../../../shared/lib/format'
import type { Snapshot } from './feed'
import { npt } from './orders'
import { Dialog } from './Dialog'

export type InvestorTrade = Trade & Pick<Order,'side'|'type'>
const tabs = ['Open Orders','Order History','Trade History','Holdings'] as const
export function Activity({open, orders, trades, portfolio, currency, busy, cancel}: {
  open:Snapshot<Order[]>; orders:Snapshot<Order[]>; trades:Snapshot<InvestorTrade[]>; portfolio:Snapshot<Portfolio>; currency:string; busy:boolean; cancel:(id:number)=>void
}) {
  const [tab,setTab] = useState<number>(0), [target,setTarget] = useState<Order|null>(null)
  const feed = [open,orders,trades,portfolio][tab]
  const price = `Price (${currency})`
  const cols = tab === 3 ? ['Instrument','Shares',`Average cost (${currency})`,`Last ${price.toLowerCase()}`,`Value (${currency})`] : ['Instrument','Time (NPT)','Side','Type',price, ...(tab === 2 ? ['Shares',`Value (${currency})`] : ['Filled / shares','Status',...(tab === 0 ? ['Action'] : [])])]
  const rows = tab === 3 ? portfolio.data?.holdings.map(h => ({id:h.stockId, cells:[h.symbol,h.quantity,num(h.averageBuyPrice),num(h.currentPrice),num(h.currentValue)]})) : tab === 2 ? trades.data?.map(t => ({id:t.id,cells:[t.symbol,npt(t.tradedAt),t.side,t.type,num(t.price),t.quantity,num(t.totalValue)]})) : (tab === 0 ? open : orders).data?.map(o => ({id:o.id,cells:[o.symbol,npt(o.createdAt),o.side,o.type,o.type === 'Limit' ? num(o.limitPrice) : 'Market',`${o.filledQuantity} / ${o.quantity}`,o.status === 'PartiallyFilled' ? 'Partially filled' : o.status,...(tab === 0 ? [<button key="cancel" disabled={busy || open.stale} onClick={() => setTarget(o)} aria-label={`Cancel order ${o.id}`}>Cancel</button>] : [])]}))
  return <section className="mt-panel mt-activity" aria-label="Account activity"><nav aria-label="Activity views">{tabs.map((name,i) => <button aria-pressed={i===tab} key={name} onClick={() => setTab(i)}>{name}{i === 0 && open.data && <sup>{open.data.length}</sup>}</button>)}</nav>
    {feed.stale && <p role="status">{tabs[tab]} stale · {feed.error || 'Refreshing…'}</p>}
    {tab === 0 && open.data?.length ? <ul className="mt-open-orders-mobile" aria-label="Open orders">
      {open.data.map(order => <li className="mt-open-order-card" key={order.id}>
        <div className="mt-open-order-head"><div><b>{order.symbol}</b><small>#{order.id} · {order.side} {order.type}</small></div><span>{order.status === 'PartiallyFilled' ? 'Partially filled' : order.status}</span></div>
        <div className="mt-open-order-action"><p><small>Remaining</small><strong>{Math.max(0, order.quantity - order.filledQuantity)} shares</strong></p><button disabled={busy || open.stale} onClick={() => setTarget(order)} aria-label={`Cancel order ${order.id}`}>Cancel</button></div>
      </li>)}
    </ul> : null}
    <div className={`mt-table-scroll ${tab === 0 ? 'mt-open-orders-table' : ''}`} tabIndex={0} role="region" aria-label={tabs[tab]}><table><thead><tr>{cols.map(c => <th key={c}>{c}</th>)}</tr></thead><tbody>{rows?.map(r => <tr key={r.id}>{r.cells.map((c,i) => <td key={cols[i]} className={c === 'Buy' ? 'mt-up' : c === 'Sell' ? 'mt-down' : ''}>{c}</td>)}</tr>)}</tbody></table></div>
    {!rows?.length && <p>{!rows ? feed.error ? 'Unavailable.' : 'Loading…' : `No ${tabs[tab].toLowerCase()} yet.`}</p>}
    {target && <Dialog title="Cancel open order?" close={()=>setTarget(null)}><p>Cancel the remaining shares of #{target.id} · {target.side} {target.symbol}?</p><button onClick={()=>setTarget(null)}>Keep order</button><button disabled={busy || open.stale || !open.data?.some(o=>o.id===target.id)} onClick={()=>{cancel(target.id);setTarget(null)}}>Confirm cancellation</button></Dialog>}
  </section>
}
