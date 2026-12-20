import { ChevronDown } from 'lucide-react'
import { useState } from 'react'
import type { Stock } from '../../../shared/api/types'
import { num, signed } from '../../../shared/lib/format'
import { Dialog } from './Dialog'

export function Quote({stock, stocks, select}: {stock: Stock; stocks: Stock[]; select: (s:Stock) => void}) {
  const [open, setOpen] = useState(false), [search, setSearch] = useState('')
  const list = stocks.filter(s => `${s.symbol} ${s.companyName}`.toLowerCase().includes(search.trim().toLowerCase()))
  const change = stock.currentPrice - stock.previousClose
  return <section className="mt-quote" aria-label="Selected instrument"><button className="mt-picker" aria-label={`Search stocks, selected ${stock.symbol}`} onClick={() => {setSearch(''); setOpen(true)}}><i>{stock.symbol.slice(0,2)}</i><span><b>{stock.symbol}</b><small>{stock.companyName}</small></span><ChevronDown size={14}/></button>
    <div className="mt-last"><strong>{num(stock.currentPrice)}</strong><small className={change > 0 ? 'mt-up' : change < 0 ? 'mt-down' : ''}>{signed(change)} ({signed(stock.changePercent)}%)</small></div>
    <div className="mt-metrics">{[['Day high',stock.dayHigh == null ? '—' : num(stock.dayHigh)],['Day low',stock.dayLow == null ? '—' : num(stock.dayLow)],['Volume (shares)',stock.volumeToday.toLocaleString()]].map(([k,v]) => <div key={k}><small>{k}</small><b>{v}</b></div>)}</div><span className="mt-tag">UTC trading day</span>
    {open && <Dialog title="Choose an instrument" close={() => setOpen(false)}><input data-mt-focus aria-label="Search symbol or company" placeholder="Search symbol or company" value={search} onChange={e => setSearch(e.target.value)}/><div className="mt-list">{!list.length && 'No matching instruments.'}{list.map(s => <button key={s.id} onClick={() => { select(s); setOpen(false) }}><b>{s.symbol}</b> {s.companyName}</button>)}</div></Dialog>}
  </section>
}
