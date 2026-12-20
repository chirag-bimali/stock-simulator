import { useEffect, useId, useRef, useState, type KeyboardEvent as ReactKeyboardEvent, type PointerEvent as ReactPointerEvent } from 'react'
import type { Candle } from '../../../../shared/ui/CandleChart'
import type { indicators } from './indicators'
import { MAX_PRICE_SCALE, MIN_PRICE_SCALE, clampPriceScale, priceScaleRange, stepPriceScale } from './priceScale'
import { wheelZoomFactor } from './viewport'

export type Row = Candle & ReturnType<typeof indicators>[number]
export type Style = 'Candles' | 'Line' | 'Area' | 'OHLCV'
export type Studies = { ma: boolean; rsi: boolean; macd: boolean }
const up = '#15803d', down = '#b91c1c', gold = '#92400e', blue = '#1d4ed8'
const price = (value: number | null) => value === null ? '—' : value.toFixed(2)
const time = new Intl.DateTimeFormat('en-GB', { timeZone: 'Asia/Kathmandu', hour: '2-digit', minute: '2-digit' })
const date = new Intl.DateTimeFormat('en-GB', { timeZone: 'Asia/Kathmandu', month: 'short', day: '2-digit', year: 'numeric' })
const day = new Intl.DateTimeFormat('en-GB', { timeZone: 'Asia/Kathmandu', month: 'short', day: '2-digit' })
const noop = () => {}
const BADGE_HALF = 8
function capture(target: Element, pointerId: number) {
  try { target.setPointerCapture(pointerId) } catch { /* the pointer may already be gone */ }
}

interface Props {
  rows: Row[]; style: Style; studies: Studies; index: number | null; daily: boolean
  inspect?: (index: number | null) => void; pan?: (steps: number) => void; zoom?: (factor: number) => void
  priceScale?: number | null; onPriceScale?: (scale: number | null) => void
}

export function Plot({ rows, style, studies, index, daily, inspect = noop, pan = noop, zoom = noop,
  priceScale = null, onPriceScale = noop }: Props) {
  const svg = useRef<SVGSVGElement>(null), plot = useRef<HTMLDivElement>(null), drag = useRef<number | null>(null)
  const priceDrag = useRef<{ id: number; startY: number; startScale: number } | null>(null)
  const touches = useRef(new Map<number, { x: number; y: number }>())
  const pinch = useRef<number | null>(null)
  const clipId = `mc-price-clip-${useId().replace(/[^a-zA-Z0-9_-]/g, '')}`
  const [size, setSize] = useState({ width: 640, height: 260 })
  useEffect(() => {
    const el = svg.current!, host = plot.current!
    const observer = new ResizeObserver(([entry]) => setSize({ width: entry.contentRect.width, height: entry.contentRect.height }))
    observer.observe(el)
    function wheel(event: WheelEvent) {
      if (!event.deltaY || event.defaultPrevented) return
      event.preventDefault(); zoom(wheelZoomFactor(event.deltaY, event.deltaMode))
    }
    host.addEventListener('wheel', wheel, { passive: false })
    return () => { observer.disconnect(); host.removeEventListener('wheel', wheel) }
  }, [zoom])

  const w = Math.max(200, size.width), h = Math.max(144, size.height)
  const axis = Math.max(57, ...rows.map(r => price(r.high).length * 6 + 8))
  const right = w - axis, step = (right - 6) / rows.length
  const bottom = h - 22, volH = Math.min(34, h * 0.1), panel = Math.min(45, h * 0.15)
  const volBottom = bottom - (Number(studies.rsi) + Number(studies.macd)) * panel
  const base = volBottom - volH - 5, top = 10
  const x = (i: number) => 3 + step * (i + 0.5)
  const low = Math.min(...rows.map(b => Math.min(b.low, studies.ma ? b.sma ?? b.low : b.low)))
  const high = Math.max(...rows.map(b => Math.max(b.high, studies.ma ? b.sma ?? b.high : b.high)))
  const domain = priceScaleRange(low, high, priceScale)
  const y = (p: number) => base - (p - domain.low) / (domain.high - domain.low) * (base - top)
  const maxVol = Math.max(1, ...rows.map(b => b.volume))
  const mark = rows[Math.min(index ?? rows.length - 1, rows.length - 1)]
  const markY = y(mark.close)
  const showBadge = markY - BADGE_HALF >= top && markY + BADGE_HALF <= base
  const color = (r: Row) => r.close >= r.open ? up : down
  function path(key: 'close' | 'sma' | 'rsi' | 'macd' | 'signal', scale: (v: number) => number) {
    let move = true
    return rows.map((r, i) => {
      const val = r[key]; if (val === null) { move = true; return '' }
      const command = move ? 'M' : 'L'; move = false
      return `${command}${x(i)},${scale(val)}`
    }).join(' ')
  }
  const closePath = path('close', y)
  const width = Math.min(18, step * 0.65)
  const ticks = [...new Set(Array.from({ length: w < 420 ? 3 : 5 }, (_, i) => Math.round(i * (rows.length - 1) / (w < 420 ? 2 : 4))))]
  const rsiY = (v: number) => volBottom + panel - 2 - v / 100 * (panel - 5)
  const macMax = Math.max(0.000001, ...rows.flatMap(r => [Math.abs(r.macd ?? 0), Math.abs(r.signal ?? 0), Math.abs(r.histogram ?? 0)]))
  const macY = (v: number) => bottom - panel / 2 - v / macMax * (panel / 2 - 3)
  function pick(clientX: number) {
    const px = clientX - svg.current!.getBoundingClientRect().left
    inspect(Math.max(0, Math.min(rows.length - 1, Math.floor((px - 3) / step))))
  }
  function releasePointer(event: ReactPointerEvent<SVGSVGElement>) {
    if (event.pointerType === 'touch') {
      touches.current.delete(event.pointerId)
      if (touches.current.size < 2) pinch.current = null
    }
    drag.current = null
  }
  function axisDown(event: ReactPointerEvent<HTMLDivElement>) {
    if (event.pointerType === 'mouse' && event.button !== 0) return
    event.stopPropagation()
    event.currentTarget.focus()
    capture(event.currentTarget, event.pointerId)
    priceDrag.current = { id: event.pointerId, startY: event.clientY, startScale: priceScale ?? 1 }
  }
  function axisMove(event: ReactPointerEvent<HTMLDivElement>) {
    event.stopPropagation()
    const start = priceDrag.current
    if (!start || start.id !== event.pointerId) return
    onPriceScale(clampPriceScale(start.startScale * Math.exp((start.startY - event.clientY) * 0.005)))
  }
  function axisEnd(event: ReactPointerEvent<HTMLDivElement>) {
    event.stopPropagation()
    if (priceDrag.current?.id === event.pointerId) priceDrag.current = null
  }
  function axisKey(event: ReactKeyboardEvent<HTMLDivElement>) {
    if (event.key === 'ArrowUp' || event.key === 'ArrowDown') {
      event.preventDefault(); event.stopPropagation()
      onPriceScale(stepPriceScale(priceScale, event.key === 'ArrowUp' ? 1 : -1))
    } else if (event.key === 'Enter' || event.key === 'Home' || event.key === '0') {
      event.preventDefault(); event.stopPropagation(); onPriceScale(null)
    }
  }
  return <>
    <div className="mc-readout" aria-live="off">
      {(['open','high','low','close'] as const).map(k => <span key={k}>{k[0].toUpperCase()} <b style={{color: color(mark)}}>{price(mark[k])}</b></span>)}
      <span>V {mark.volume.toLocaleString('en-US')}</span>
      {studies.ma && <span style={{color: gold}}>SMA 14 {price(mark.sma)}</span>}
      {studies.rsi && <span style={{color: blue}}>RSI 14 {price(mark.rsi)}</span>}
      {studies.macd && <><span style={{color: blue}}>MACD 12/26/9 {price(mark.macd)}</span><span style={{color: gold}}>Signal {price(mark.signal)}</span><span>Histogram {price(mark.histogram)}</span></>}
      {index !== null && <span>{date.format(new Date(mark.startedAt))} {time.format(new Date(mark.startedAt))} NPT</span>}
    </div>
    <div className="mc-plot-wrap" ref={plot}>
    <svg ref={svg} className="mc-plot" viewBox={`0 0 ${w} ${h}`} preserveAspectRatio="none" tabIndex={0} role="group"
      aria-label="Price chart. Left and right arrows inspect candles, Shift plus an arrow pans, plus and minus zoom, 0 resets price scale. Drag the price axis to stretch or compress prices."
      onPointerDown={e => {
        if (e.pointerType === 'touch') {
          touches.current.set(e.pointerId, { x: e.clientX, y: e.clientY })
          capture(e.currentTarget, e.pointerId)
          if (touches.current.size === 2) {
            drag.current = null
            const [a, b] = [...touches.current.values()]
            pinch.current = Math.hypot(a.x - b.x, a.y - b.y)
            return
          }
        }
        if (e.button !== 0) return
        capture(e.currentTarget, e.pointerId); drag.current = e.clientX; pick(e.clientX)
      }}
      onPointerMove={e => {
        if (e.pointerType === 'touch' && touches.current.has(e.pointerId)) {
          touches.current.set(e.pointerId, { x: e.clientX, y: e.clientY })
          if (touches.current.size >= 2) {
            const [a, b] = [...touches.current.values()]
            const distance = Math.hypot(a.x - b.x, a.y - b.y)
            if (pinch.current && distance > 0) {
              if (Math.abs(distance / pinch.current - 1) > 0.01) { zoom(pinch.current / distance); pinch.current = distance }
            } else pinch.current = distance
            return
          }
        }
        if (drag.current === null) { pick(e.clientX); return }
        const steps = Math.trunc((drag.current - e.clientX) / step)
        if (steps) { drag.current -= steps * step; pan(steps) }
      }} onPointerUp={releasePointer} onPointerCancel={releasePointer}
      onLostPointerCapture={releasePointer} onPointerLeave={() => { if (drag.current === null && touches.current.size === 0) inspect(null) }}
      onKeyDown={e => {
        if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
          e.preventDefault(); const direction = e.key === 'ArrowLeft' ? -1 : 1
          if (e.shiftKey) pan(direction * 5)
          else inspect(Math.max(0, Math.min(rows.length - 1, (index ?? rows.length - 1) + direction)))
        } else if (['+', '=', '-'].includes(e.key)) { e.preventDefault(); zoom(e.key === '-' ? 6 / 5 : 5 / 6) }
        else if (e.key === '0') { e.preventDefault(); onPriceScale(null) }
        else if (e.key === 'Escape') inspect(null)
      }}>
      <defs><clipPath id={clipId}><rect x={0} y={top} width={right} height={base - top}/></clipPath></defs>
      {[0, 1, 2, 3, 4].map(t => { const p = domain.high - (domain.high - domain.low) * t / 4, ty = y(p)
        const showLabel = !showBadge || !(ty >= markY - 11 && ty <= markY + 15)
        return <g key={t} className="mc-price-tick">
        <line className="mc-grid" x2={right} y1={ty} y2={ty}/>{showLabel && <text className="mc-price-tick-text" x={right + 5} y={ty + 3}>{price(p)}</text>}</g> })}
      {ticks.map(i => <g key={i}><line className="mc-grid" x1={x(i)} x2={x(i)} y1={top} y2={base}/>
        <text x={i === 0 ? 4 : x(i)} y={h - 5} textAnchor={i === 0 ? 'start' : i === rows.length - 1 ? 'end' : 'middle'}>{(daily ? day : time).format(new Date(rows[i].startedAt))}</text></g>)}
      <g className="mc-price-series" clipPath={`url(#${clipId})`}>
        {style === 'Area' && <path d={`${closePath} L${x(rows.length-1)},${base} L${x(0)},${base} Z`} fill="var(--accent, #4f46e5)" opacity=".12"/>}
        {(style === 'Line' || style === 'Area') && <><path d={closePath} fill="none" stroke="var(--accent, #4f46e5)" strokeWidth="1.7"/>{rows.length === 1 && <circle cx={x(0)} cy={markY} r="2" fill="var(--accent, #4f46e5)"/>}</>}
        {rows.map((r, i) => { const cx = x(i)
          return <g key={r.startedAt} fill={color(r)}>
            {(style === 'Candles' || style === 'OHLCV') && <line x1={cx} x2={cx} y1={y(r.high)} y2={y(r.low)} stroke={color(r)}/>}
            {style === 'Candles' && <rect x={cx-width/2} y={Math.min(y(r.open), y(r.close))} width={width} height={Math.max(1, Math.abs(y(r.close)-y(r.open)))}/>}
            {style === 'OHLCV' && <path d={`M${cx-width/2},${y(r.open)}h${width/2} M${cx},${y(r.close)}h${width/2}`} stroke={color(r)}/>}
          </g> })}
        {studies.ma && <path className="mc-ma" d={path('sma', y)} stroke={gold} fill="none"><title>{`SMA 14: ${price(mark.sma)}`}</title></path>}
        <line x2={right} y1={markY} y2={markY} stroke={index === null ? color(mark) : '#475569'} strokeDasharray="4 4"/>
      </g>
      <g className="mc-volume">
        {rows.map((r, i) => { const cx = x(i), v = volH * r.volume / maxVol
          return <rect key={r.startedAt} x={cx-width/2} y={volBottom-v} width={width} height={v} opacity=".5" fill={color(r)}/> })}
      </g>
      <text x={right+5} y={volBottom-3}>VOL</text>
      {studies.rsi && <g className="mc-rsi"><line className="mc-grid" x2={right} y1={rsiY(50)} y2={rsiY(50)}/><path d={path('rsi', rsiY)} fill="none" stroke={blue}/><text x={right+5} y={rsiY(50)}>RSI 14</text></g>}
      {studies.macd && <g className="mc-macd">{rows.map((r,i) => r.histogram === null ? null : <rect key={r.startedAt} x={x(i)-width/2} width={width} y={Math.min(macY(0),macY(r.histogram))} height={Math.abs(macY(r.histogram)-macY(0))} fill={r.histogram >= 0 ? up : down} opacity=".65" />)}
        <path d={path('macd', macY)} fill="none" stroke={blue}/><path d={path('signal', macY)} fill="none" stroke={gold}/><text x={right+5} y={macY(0)}>MACD</text><title>{`MACD 12/26/9: ${price(mark.macd)} · Signal: ${price(mark.signal)} · Histogram: ${price(mark.histogram)}`}</title></g>}
      {showBadge && <>
        <rect className="mc-last-badge" x={right} y={markY-BADGE_HALF} width={axis-2} height={BADGE_HALF*2} rx="2" fill={color(mark)}/>
        <text x={right+4} y={markY+3} style={{ fill:'white' }}>{price(mark.close)}</text>
      </>}
      {index !== null && <line x1={x(index)} x2={x(index)} y1={top} y2={bottom} stroke="#475569" strokeDasharray="4 4"/>}
    </svg>
    <div className="mc-price-axis" role="slider"
      style={{ left: `${right / w * 100}%`, width: `${axis / w * 100}%`, height: `${base / h * 100}%` }}
      tabIndex={0}
      aria-label="Price scale. Drag up to stretch or down to compress; press Enter or Home to reset to automatic fit."
      aria-orientation="vertical" aria-valuemin={MIN_PRICE_SCALE * 100} aria-valuemax={MAX_PRICE_SCALE * 100}
      aria-valuenow={Math.round((priceScale ?? 1) * 100)}
      aria-valuetext={priceScale === null ? 'Automatic fit' : `${Math.round(priceScale * 100)}% of automatic fit`}
      title="Drag up to stretch or down to compress the price scale. Double-click or press Enter to auto-fit."
      onPointerDown={axisDown} onPointerMove={axisMove} onPointerUp={axisEnd} onPointerCancel={axisEnd}
      onLostPointerCapture={axisEnd} onDoubleClick={e => { e.stopPropagation(); onPriceScale(null) }} onKeyDown={axisKey}/>
    </div>
  </>
}
