import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import type { OrderBook, OrderBookLevel } from '../../../shared/api/types'
import { num } from '../../../shared/lib/format'
import { depth, spread } from './orders'
import type { Snapshot } from './feed'

function Levels({levels, ask, choose}: {levels: OrderBookLevel[]; ask?: boolean; choose: (price:number) => void}) {
  const rows = depth(levels), max = rows.at(-1)?.total ?? 0
  if (ask) rows.reverse()
  const best = ask ? rows.at(-1) : rows[0]
  const rest = ask ? rows.slice(0, -1) : rows.slice(1)
  const label = ask ? 'ask' : 'bid'
  const quote = (row: typeof rows[number], pinned = false) => <button key={row.price} className={`mt-level ${pinned ? 'mt-level-best' : ''}`} onClick={() => choose(row.price)} onKeyDown={event => {
    const region = event.currentTarget.closest<HTMLElement>('.mt-level-scroll')
    if (!region) return
    const canMove = event.key === 'Home' || event.key === 'PageUp'
      ? region.scrollTop > 0
      : event.key === 'End' || event.key === 'PageDown'
        ? region.scrollTop < region.scrollHeight - region.clientHeight
        : false
    if (canMove) event.preventDefault()
  }} aria-label={`Set limit price to ${row.price}, ${label}, ${row.quantity} shares`}>
    <i aria-hidden="true" style={{width:`${row.total/max*100}%`}}/><span>{num(row.price)}</span><span key={row.quantity} className="mt-flash">{row.quantity.toLocaleString()}</span><span>{row.total.toLocaleString()}</span>
  </button>
  return <div className={`mt-depth-side ${ask ? 'mt-asks' : 'mt-bids'}`}>
    <h3 className="mt-side-label">{ask ? 'Asks' : 'Bids'}</h3>
    {best ? <div className={`mt-levels ${ask ? 'mt-asks' : 'mt-bids'}`}>
      {!ask && quote(best, true)}
      <div className="mt-level-scroll" role="region" aria-label={ask ? 'Ask quote levels' : 'Bid quote levels'} tabIndex={0} onKeyDown={event => {
        const region = event.currentTarget
        if (event.target !== region) return
        const maxScrollTop = Math.max(0, region.scrollHeight - region.clientHeight)
        const currentScrollTop = region.scrollTop
        let nextScrollTop: number
        switch (event.key) {
          case 'Home': nextScrollTop = 0; break
          case 'End': nextScrollTop = maxScrollTop; break
          case 'PageUp': nextScrollTop = Math.max(0, currentScrollTop - region.clientHeight); break
          case 'PageDown': nextScrollTop = Math.min(maxScrollTop, currentScrollTop + region.clientHeight); break
          default: return
        }
        if (nextScrollTop === currentScrollTop) return
        region.scrollTop = nextScrollTop
        event.preventDefault()
      }}>{rest.map(row => quote(row))}</div>
      {ask && quote(best, true)}
    </div> : <p className="mt-level-empty">No resting {ask ? 'asks' : 'bids'}.</p>}
  </div>
}
export function Book({book, currency, choose}: {book: Snapshot<OrderBook>; currency:string; choose:(p:number) => void}) {
  const [filter,setFilter] = useState('Both sides'), [expanded,setExpanded] = useState(false)
  const [media] = useState(() => window.matchMedia('(max-width: 860px)'))
  const [isCompact, setIsCompact] = useState(media.matches)
  const depthRef = useRef<HTMLDivElement>(null)
  const foldRef = useRef<HTMLButtonElement>(null)
  const focusTarget = useRef<HTMLElement | null>(null)
  const fallbackFocused = useRef(false)
  const previousCompact = useRef(isCompact)
  const data = book.data, gap = data && spread(data)

  useEffect(() => {
    const update = () => setIsCompact(media.matches)
    const trackFocus = (event: FocusEvent) => {
      const target = event.target
      if (!(target instanceof HTMLElement)) return
      if (target === foldRef.current) {
        fallbackFocused.current = true
        return
      }
      if (target === document.body) return
      fallbackFocused.current = false
      if (depthRef.current?.contains(target)) focusTarget.current = target
      else focusTarget.current = null
    }
    media.addEventListener('change', update)
    document.addEventListener('focusin', trackFocus, true)
    return () => {
      media.removeEventListener('change', update)
      document.removeEventListener('focusin', trackFocus, true)
    }
  }, [media])

  useLayoutEffect(() => {
    if (previousCompact.current === isCompact) return
    const wasCompact = previousCompact.current
    previousCompact.current = isCompact
    const depthElement = depthRef.current
    if (isCompact && !wasCompact) {
      const target = focusTarget.current
      if (target && depthElement?.contains(target) && getComputedStyle(depthElement).display === 'none') {
        foldRef.current?.focus()
      }
      return
    }
    if (wasCompact && !isCompact) {
      const target = focusTarget.current
      if (target && depthElement?.contains(target) && getComputedStyle(depthElement).display !== 'none') {
        target.focus()
      } else if (fallbackFocused.current) {
        depthElement?.focus()
      }
    }
  }, [isCompact])

  return <section className="mt-panel mt-book"><header className="mt-heading"><h2>Order book</h2><select aria-label="Order book sides" value={filter} onChange={e => setFilter(e.target.value)}>{['Both sides','Asks','Bids'].map(x => <option key={x}>{x}</option>)}</select><button ref={foldRef} className="mt-fold" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>{expanded ? 'Hide' : 'Show'} depth</button></header>
    <div ref={depthRef} className={`mt-depth ${expanded ? 'mt-open' : ''}`} role="region" aria-label="Order book levels" tabIndex={0}>{book.stale && <p role="status">Depth stale · {book.error || 'Refreshing…'}</p>}{!data && !book.error && <p>Loading depth…</p>}
      {data && <><div className="mt-cols"><small>Price ({currency})</small><small>Shares</small><small>Total</small></div>
        {filter !== 'Bids' && <Levels ask levels={data.sells} choose={choose}/>}
        <div className="mt-spread"><span><small>Last price</small><b>{num(data.currentPrice)}</b></span><span><small>Spread</small>{gap == null ? '—' : num(gap)}</span></div>
        {filter !== 'Asks' && <Levels levels={data.buys} choose={choose}/>}</>}
    </div></section>
}
