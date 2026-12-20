import { useState } from 'react'
import type { OrderBook, OrderBookLevel } from '../../../shared/api/types'
import { num } from '../../../shared/lib/format'
import { depth, spread } from './orders'
import type { Snapshot } from './feed'

function Levels({levels, ask, choose}: {levels: OrderBookLevel[]; ask?: boolean; choose: (price:number) => void}) {
  const rows = depth(levels), max = rows.at(-1)?.total ?? 0
  if (ask) rows.reverse()
  return <div className={`mt-levels ${ask ? 'mt-asks' : 'mt-bids'}`}>
    {!rows.length && <small>No resting {ask ? 'asks' : 'bids'}.</small>}
    {rows.map(row => <button key={row.price} className="mt-level" onClick={() => choose(row.price)} aria-label={`Set limit price to ${row.price}, ${ask ? 'ask' : 'bid'}, ${row.quantity} shares`}>
      <i aria-hidden="true" style={{width:`${row.total/max*100}%`}}/><span>{num(row.price)}</span><span key={row.quantity} className="mt-flash">{row.quantity.toLocaleString()}</span><span>{row.total.toLocaleString()}</span>
    </button>)}
  </div>
}
export function Book({book, currency, choose}: {book: Snapshot<OrderBook>; currency:string; choose:(p:number) => void}) {
  const [filter,setFilter] = useState('Both sides'), [expanded,setExpanded] = useState(false)
  const data = book.data, gap = data && spread(data)
  return <section className="mt-panel mt-book"><header className="mt-heading"><h2>Order book</h2><select aria-label="Order book sides" value={filter} onChange={e => setFilter(e.target.value)}>{['Both sides','Asks','Bids'].map(x => <option key={x}>{x}</option>)}</select><button className="mt-fold" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>{expanded ? 'Hide' : 'Show'} depth</button></header>
    <div className={`mt-depth ${expanded ? 'mt-open' : ''}`}>{book.stale && <p role="status">Depth stale · {book.error || 'Refreshing…'}</p>}{!data && !book.error && <p>Loading depth…</p>}
      {data && <><div className="mt-cols"><small>Price ({currency})</small><small>Shares</small><small>Total</small></div>
        {filter !== 'Bids' && <Levels ask levels={data.sells} choose={choose}/>}
        <div className="mt-spread"><span><small>Last price</small><b>{num(data.currentPrice)}</b></span><span><small>Spread</small>{gap == null ? '—' : num(gap)}</span></div>
        {filter !== 'Asks' && <Levels levels={data.buys} choose={choose}/>}</>}
    </div></section>
}
