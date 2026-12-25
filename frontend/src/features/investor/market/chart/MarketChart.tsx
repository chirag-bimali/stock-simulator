import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { request } from '../../../../shared/api/client'
import type { Candle } from '../../../../shared/ui/CandleChart'
import { candleFeed, type CandleState } from './feed'
import { indicators } from './indicators'
import { HistoryControl } from './HistoryControl'
import { nptDay, warmup } from './history'
import { useHistoryPage } from './useHistoryPage'
import { Plot, type Studies, type Style } from './Plot'
import { MAX_PRICE_SCALE, MIN_PRICE_SCALE, stepPriceScale } from './priceScale'
import { LIVE_CANDLE_LIMIT, LIVE_INITIAL_LIMIT, SYNTHETIC_CANDLE_LIMIT, clampCandleCount, nextLiveHistoryBudget, pinnedWindowEnd, shouldExpandLiveHistory } from './viewport'
import { createExecutedSlots, earlierTradeEnd, mergeExecutedCandles } from './executedHistory'
import { useExecutedHistory } from './useExecutedHistory'
import './chart.css'

const frames = { '1m': 60, '5m': 300, '15m': 900, '30m': 1800, '1H': 3600, '4H': 14400, '1D': 86400 }
const subscribe = candleFeed((path, signal) => request<Candle[]>(path, { signal }), 4000)
const nptDateTime = new Intl.DateTimeFormat('en-GB', { timeZone: 'Asia/Kathmandu', dateStyle: 'medium', timeStyle: 'short' })
interface Props { stockId: number; symbol: string; companyName?: string; currencySymbol: string }

export function MarketChart(props: Props) {
  const [seconds, setSeconds] = useState(900)
  const [style, setStyle] = useState<Style>('Candles')
  const [studies, setStudies] = useState<Studies>({ ma: true, rsi: false, macd: false })
  const [expanded, setExpanded] = useState(false)
  return <StockChart key={`${props.stockId}:${props.symbol}`} {...props} {...{seconds, setSeconds, style, setStyle, studies, expanded, setExpanded}}
    toggle={key => setStudies(s => ({ ...s, [key]: !s[key] }))}/>
}

interface Settings extends Props {
  seconds: number; setSeconds: (v: number) => void; style: Style; setStyle: (v: Style) => void
  studies: Studies; toggle: (key: keyof Studies) => void; expanded: boolean; setExpanded: (v: boolean) => void
}
interface Session extends Settings {
  synthetic: boolean; setSynthetic: (v: boolean) => void; before: string | null; setBefore: (v: string | null) => void
}
interface LiveSession { key: string; budget: number; attempt: number; loaded: number; demanded: boolean }
const freshLive = (key: string): LiveSession => ({ key, budget: LIVE_INITIAL_LIMIT, attempt: 0, loaded: 0, demanded: false })
function StockChart(props: Settings) {
  const [synthetic, setSynthetic] = useState(false), [before, setBefore] = useState<string | null>(null)
  return <ChartSession key={props.seconds} {...props} {...{ synthetic, setSynthetic, before, setBefore }}/>
}
function ChartSession({ stockId, symbol, companyName, currencySymbol, seconds, setSeconds, style, setStyle, studies, toggle, expanded, setExpanded, synthetic, setSynthetic, before, setBefore }: Session) {
  const [state, setState] = useState<CandleState>({ candles: null, error: false })
  const [now, setNow] = useState<number | null>(null)
  const [count, setCount] = useState(72), [anchor, setAnchor] = useState<string | null>(null)
  const [executedEnd, setExecutedEnd] = useState<string | null>(null)
  const [priceScale, setPriceScale] = useState<number | null>(null)
  const [selected, select] = useState<string | null>(null)
  const dialog = useRef<HTMLDialogElement>(null), expandButton = useRef<HTMLButtonElement>(null)
  const chartRoot = useRef<HTMLElement>(null), previousJump = useRef(false), earlierButton = useRef<HTMLButtonElement>(null)
  const showSynthetic = synthetic
  const visibleCount = Math.max(1, Math.round(count))
  const step = seconds * 1000
  const liveBoundary = now === null ? null : Math.floor(now / step) * step
  const displayedEnd = executedEnd ? Date.parse(executedEnd) : (liveBoundary ?? 0) + step
  const timeSlots = useMemo(() => showSynthetic || liveBoundary === null ? [] : createExecutedSlots(new Date(displayedEnd).toISOString(), visibleCount, seconds),
    [displayedEnd, liveBoundary, seconds, showSynthetic, visibleCount])
  const historyBefore = executedEnd ?? (liveBoundary === null ? '' : new Date(liveBoundary).toISOString())
  const historyCount = executedEnd ? visibleCount : Math.max(1, visibleCount - 1)
  const historyEnabled = !showSynthetic && liveBoundary !== null
  const executedHistory = useExecutedHistory(historyEnabled, stockId, seconds, historyCount, historyBefore)
  const expectedHistoryKey = `${stockId}:${seconds}:${historyCount}:${historyBefore}`
  const activeHistory = historyEnabled && executedHistory.snapshot.key === expectedHistoryKey
  const executedPage = activeHistory ? executedHistory.snapshot.page : null
  const historyLoading = !activeHistory || executedHistory.snapshot.loading
  const historyError = activeHistory ? executedHistory.snapshot.error : null
  const sessionKey = `${stockId}:${symbol}:${seconds}:${showSynthetic}`
  const [liveSession, setLiveSession] = useState<LiveSession>(() => freshLive(''))
  const live = liveSession.key === sessionKey ? liveSession : freshLive(sessionKey)
  useEffect(() => {
    if (liveSession.key !== sessionKey) setLiveSession(freshLive(sessionKey))
  }, [liveSession.key, sessionKey])
  useEffect(() => {
    if (showSynthetic) return
    return subscribe(stockId, seconds, next => {
      setNow(Date.now())
      setState(previous => ({ candles: next.candles ?? previous.candles, error: next.error }))
      if (next.candles !== null && !next.error) {
        setLiveSession(current => current.key === sessionKey && current.budget === live.budget && current.loaded !== live.budget
          ? { ...current, loaded: live.budget } : current)
      }
    }, live.budget)
  }, [live.attempt, live.budget, seconds, sessionKey, showSynthetic, stockId])
  const history = useHistoryPage(stockId, seconds, showSynthetic, before, visibleCount)
  const page = showSynthetic ? history.page : null
  const candles = useMemo<Candle[] | null>(() => {
    if (showSynthetic) return page?.candles ?? null
    return mergeExecutedCandles(executedPage?.candles ?? [], executedEnd === null ? state.candles ?? [] : [])
  }, [executedEnd, executedPage, page, showSynthetic, state.candles])
  function navigate(cursor: string | null) { history.clear(); setBefore(cursor); setAnchor(null); select(null) }
  useEffect(() => { if (expanded) dialog.current?.showModal() }, [expanded])
  const rows = useMemo(() => {
    if (!candles) return []
    const all = indicators(candles.map(r => r.close))
    return candles.map((row,i) => ({ ...row, ...all[i] })).slice(showSynthetic ? warmup(page) : 0)
  }, [candles, page, showSynthetic])
  const viewAnchor = showSynthetic ? history.anchor : anchor
  const end = pinnedWindowEnd(rows, viewAnchor)
  const visible = showSynthetic ? rows.slice(Math.max(0, end-visibleCount), end) : rows
  const first = showSynthetic ? visible.at(0)?.startedAt : timeSlots[0]
  const last = showSynthetic ? visible.at(-1)?.startedAt : timeSlots.at(-1)
  const older = showSynthetic && page && first && Date.parse(first) > Math.floor(Date.parse(page.startUtc)/step)*step
  const newer = showSynthetic && page && last && Date.parse(last) + step < Date.parse(page.endUtc)
  const index = showSynthetic
    ? visible.findIndex(r => r.startedAt === selected)
    : timeSlots.findIndex(time => time === selected)
  const maxCount = showSynthetic
    ? (page?.nextBefore ? SYNTHETIC_CANDLE_LIMIT : Math.min(rows.length, SYNTHETIC_CANDLE_LIMIT))
    : LIVE_CANDLE_LIMIT
  useEffect(() => {
    if (showSynthetic || live.loaded !== live.budget || live.budget >= LIVE_CANDLE_LIMIT) return
    if (!shouldExpandLiveHistory(rows, visibleCount, anchor, live.budget, live.demanded)) return
    const next = nextLiveHistoryBudget(live.budget)
    if (next === live.budget) return
    setLiveSession(current => ({ ...(current.key === sessionKey ? current : freshLive(sessionKey)), key: sessionKey, budget: next }))
  }, [anchor, live.budget, live.demanded, live.loaded, rows, sessionKey, showSynthetic, visibleCount])
  function retryLive() {
    setLiveSession(current => {
      const base = current.key === sessionKey ? current : freshLive(sessionKey)
      return { ...base, attempt: base.attempt + 1 }
    })
  }
  function pan(steps: number) {
    if (showSynthetic) history.pan(steps)
    else if (liveBoundary !== null && timeSlots.length) {
      const end = executedEnd ? Date.parse(executedEnd) : liveBoundary + step
      const next = end + steps * step
      setExecutedEnd(next >= liveBoundary + step ? null : new Date(next).toISOString())
    }
    select(null)
  }
  const earlierEnd = executedPage ? earlierTradeEnd(executedPage, seconds) : null
  const showEarlier = Boolean(!showSynthetic && activeHistory && !historyLoading && !historyError && candles?.length === 0 && earlierEnd)
  useEffect(() => {
    if (previousJump.current && !showEarlier) chartRoot.current?.querySelector<SVGSVGElement>('.mc-plot')?.focus()
    previousJump.current = showEarlier
  }, [showEarlier])
  const zoom = useCallback((factor: number) => {
    setCount(n => clampCandleCount(n * factor, maxCount)); select(null)
    if (!showSynthetic && factor > 1) {
      setLiveSession(current => {
        const base = current.key === sessionKey ? current : freshLive(sessionKey)
        return base.demanded ? base : { ...base, key: sessionKey, demanded: true }
      })
    }
  }, [maxCount, sessionKey, showSynthetic])
  function restore() {
    setExpanded(false); requestAnimationFrame(() => expandButton.current?.focus())
  }
  const executedOverlay = candles?.length ? null : historyError
    ? <>Could not load executed trades in this time range. <button type="button" aria-label="Retry loading executed candle history" onClick={executedHistory.retry}>Retry</button></>
    : state.candles === null && state.error
      ? <>Could not load live candles. <button type="button" aria-label="Retry loading candles" onClick={retryLive}>Retry</button></>
      : historyLoading || state.candles === null
        ? 'Loading executed trades…'
        : <><span>No executed trades in this time range.</span>{earlierEnd
          ? <button ref={earlierButton} type="button" onClick={() => { setExecutedEnd(earlierEnd); select(null) }}>Show earlier trades</button>
          : <small>No earlier executed trades.</small>}</>
  const content = <section ref={chartRoot} className="market-chart" aria-label={`${symbol} market chart`}>
    <div className="mc-head"><div><small>Market chart <i>/</i> {currencySymbol}</small><h2>{companyName?.trim() || symbol}</h2></div>
      <HistoryControl enabled={showSynthetic} page={page} jump={navigate} toggle={() => {
        navigate(null); setExecutedEnd(null); setCount(72); setState({ candles: null, error: false }); setSynthetic(!synthetic)
      }}/>
      <button type="button" ref={expandButton} aria-label={expanded ? 'Restore chart' : 'Expand chart'} onClick={() => expanded ? restore() : setExpanded(true)}><svg aria-hidden="true" width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="currentColor"><path d={expanded ? 'M1 5h4V1m6 0v4h4M1 11h4v4m6 0v-4h4' : 'M2 6V2h4m4 0h4v4M2 10v4h4m4 0h4v-4'}/></svg></button></div>
    <div className="mc-tools" role="group" aria-label="Candle interval and chart style">
      {Object.entries(frames).map(([label, value]) => <button key={label} type="button" aria-pressed={seconds === value} onClick={() => setSeconds(value)}>{label}</button>)}
      <select aria-label="Chart style" value={style} onChange={e => setStyle(e.target.value as Style)}>{['Candles','Line','Area','OHLCV'].map(name => <option key={name}>{name}</option>)}</select></div>
    {!showSynthetic && executedEnd && first && last && <div className="mc-history-caption"><span><b>Executed trades</b> · {nptDateTime.format(new Date(first))} – {nptDateTime.format(new Date(Date.parse(last) + step))} NPT</span>
      <button type="button" onClick={() => { setExecutedEnd(null); select(null) }}>Back to live</button></div>}
    {showSynthetic && <div className="mc-history-caption"><span><b>Synthetic history</b>{last && ` · ${nptDay(Date.parse(last))} NPT`}
      {first && page && Date.parse(first) < Date.parse(page.listedAt) && <small>Pre-listing · simulated, not executed trades</small>}
      {page && visible.length > 0 && <small role="status" style={{ minHeight: '1.4em' }}><span className="mc-history-boundary">{!older ? 'Start of published history' : !newer ? 'End of published history' : ''}</span>
        {history.loading && <span className="mc-history-loading">{history.loading === 'initial' ? '' : `Loading ${history.loading} synthetic history…`}</span>}</small>}</span>
      <button type="button" disabled={!older} onClick={() => pan(-visibleCount)}>Older</button>
      <button type="button" disabled={!newer} onClick={() => pan(visibleCount)}>Newer</button></div>}
    {!showSynthetic && state.error && <p className="mc-warning" role="status">{state.candles === null ? 'Could not load candles.' : 'Showing last received candles.'} Retrying… <button type="button" aria-label="Retry loading candles" onClick={retryLive}>Retry</button></p>}
    {!showSynthetic && historyError && candles?.length && <p className="mc-warning" role="status">Could not load executed trades for this time range. <button type="button" aria-label="Retry loading executed candle history" onClick={executedHistory.retry}>Retry</button></p>}
    {showSynthetic && visible.length > 0 && history.failure && <p className="mc-warning" role="status">{history.failure.message} <button type="button" aria-label={history.failure.publicationChanged ? 'Reload synthetic history' : `Retry loading ${history.failure.direction} history`} onClick={history.failure.publicationChanged ? history.reload : history.retry}>{history.failure.publicationChanged ? 'Reload history' : 'Retry'}</button></p>}
    {showSynthetic
      ? visible.length ? <Plot rows={visible} index={index < 0 ? null : index} inspect={i => select(i === null ? null : visible[i]?.startedAt ?? null)} daily={seconds >= 14400} {...{style, studies, zoom, priceScale, onPriceScale: setPriceScale}} pan={pan}/>
        : <div className="mc-empty" role="status">{history.error ? <>{history.error} <button type="button" onClick={history.retry}>Retry</button></> : page ? 'No synthetic candles for this date.' : 'Loading synthetic history…'}</div>
      : <Plot rows={rows} timeSlots={timeSlots} overlay={executedOverlay} index={index < 0 ? null : index}
        inspect={i => select(i === null ? null : timeSlots[i] ?? null)} daily={seconds >= 14400}
        {...{style, studies, zoom, priceScale, onPriceScale: setPriceScale}} pan={pan}/>}
    <div className="mc-footer" role="group" aria-label="Chart indicators and zoom">
      <div className="mc-group mc-studies" role="group" aria-label="Indicators">
        {([['ma','MA','SMA 14'],['rsi','RSI','Wilder RSI 14'],['macd','MACD','MACD 12/26/9 · Signal 9 · Histogram']] as const).map(([key,title,label]) => <button key={key} type="button" title={label} aria-label={label} aria-pressed={studies[key]} onClick={() => toggle(key)}>{title}</button>)}
      </div>
      <small>Scroll to zoom · Drag to pan · Drag price axis to scale · NPT</small>
      <div className="mc-group mc-price" role="group" aria-label="Price scale">
        <span className="mc-group-label" aria-hidden="true">Price</span>
        <button type="button" aria-label="Compress price scale" title="Compress price scale" disabled={(priceScale ?? 1) <= MIN_PRICE_SCALE + 1e-9} onClick={() => setPriceScale(stepPriceScale(priceScale, -1))}>Compress</button>
        <button type="button" aria-label="Stretch price scale" title="Stretch price scale" disabled={(priceScale ?? 1) >= MAX_PRICE_SCALE - 1e-9} onClick={() => setPriceScale(stepPriceScale(priceScale, 1))}>Stretch</button>
        <button type="button" aria-label="Reset price scale to auto-fit" aria-pressed={priceScale === null} title="Fit price scale automatically" onClick={() => setPriceScale(null)}>Auto</button>
      </div>
      <div className="mc-group mc-time" role="group" aria-label="Time zoom">
        <span className="mc-group-label" aria-hidden="true">Time</span>
        <button type="button" aria-label="Zoom out" disabled={count >= maxCount} onClick={() => zoom(6 / 5)}>−</button>
        <button type="button" aria-label="Zoom in" disabled={count <= 12 || showSynthetic && rows.length <= 12} onClick={() => zoom(5 / 6)}>+</button>
      </div>
    </div>
  </section>
  return expanded ? <dialog className="mc-dialog" aria-label={`${symbol} expanded chart`} ref={dialog} onCancel={e => { e.preventDefault(); restore() }}>{content}</dialog> : content
}
