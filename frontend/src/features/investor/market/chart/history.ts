import type { Candle } from '../../../../shared/ui/CandleChart'

export interface HistoryPage {
  source: 'Synthetic demo history'; candles: Candle[]; startUtc: string; endUtc: string
  nextBefore: string | null; listedAt: string; version: string
}

const dayMs = 86_400_000, nptOffset = 345 * 60_000
export const MAX_WARMUP = 60
export const MAX_HISTORY_CANDLES = 1500
export const HISTORY_EDGE_MARGIN = 24
export const EXECUTED_ONLY_SYMBOLS = new Set(['HGEN'])
export function isExecutedTradesOnly(symbol: string) {
  return EXECUTED_ONLY_SYMBOLS.has(String(symbol ?? '').trim().toUpperCase())
}
export function allowsSyntheticHistory(symbol: string) {
  return !isExecutedTradesOnly(symbol)
}
export function syntheticHistoryRequested(enabled: boolean, symbol: string) {
  return enabled && allowsSyntheticHistory(symbol)
}
export function syntheticHistoryPath(stockId: number, symbol: string, query: URLSearchParams) {
  return allowsSyntheticHistory(symbol) ? `/market/stocks/${stockId}/demo-candles?${query}` : null
}
export const nptDay = (ms: number) => new Date(ms + nptOffset).toISOString().slice(0, 10)
export function beforeEndOfDay(date: string, endUtc: string) {
  return new Date(Math.min(Date.parse(`${date}T00:00:00+05:45`) + dayMs, Date.parse(endUtc))).toISOString()
}

// Merge contiguous cursor pages into one time-ordered series. The first page
// keeps the publication metadata, and the oldest page keeps the older cursor.
export function mergeHistoryPages(pages: (HistoryPage | null | undefined)[]): HistoryPage | null {
  const list = pages.filter((page): page is HistoryPage => Boolean(page))
  if (!list.length) return null
  const byTime = new Map<number, Candle>()
  for (const page of list) {
    for (const candle of page.candles) {
      const time = Date.parse(candle.startedAt)
      if (!byTime.has(time)) byTime.set(time, candle)
    }
  }
  const candles = [...byTime.entries()].sort(([a], [b]) => a - b).map(([, candle]) => candle)
  const startOf = (page: HistoryPage) => page.candles.length ? Date.parse(page.candles[0].startedAt) : Infinity
  const oldest = list.reduce((a, b) => startOf(b) < startOf(a) ? b : a)
  return { ...list[0], candles, nextBefore: oldest.nextBefore }
}

// Reserve preceding closes for indicators even when the user pans to the page edge.
// At the publication floor there are no preceding closes; show natural warmup gaps.
export const warmup = (page: HistoryPage | null) => page?.nextBefore ? Math.min(MAX_WARMUP, Math.max(0, page.candles.length - 1)) : 0

type Direction = 'older' | 'newer'
interface HistoryQuery { direction: Direction | 'initial'; before: string | null }
export interface HistorySnapshot {
  page: HistoryPage | null; anchor: string | null
  loading: HistoryQuery['direction'] | null
  failure: (HistoryQuery & { message: string; publicationChanged: boolean }) | null
}
type HistoryLoader = (before: string | null, signal: AbortSignal) => Promise<HistoryPage>

// One controller per source/stock/interval/date/reset generation. It owns only
// synthetic navigation; executed polling and its live-follow anchor stay separate.
export class SyntheticHistory {
  snapshot: HistorySnapshot = { page: null, anchor: null, loading: null, failure: null }
  private count = 72
  private direction: Direction | null = null
  private pending = 0
  private demanded = false
  private disposed = false
  private serial = 0
  private active: { id: number; query: HistoryQuery; controller: AbortController; timer: ReturnType<typeof setTimeout> } | null = null

  private seconds: number
  private load: HistoryLoader
  private changed: (state: HistorySnapshot) => void
  private timeoutMs: number
  constructor(seconds: number, load: HistoryLoader, changed: (state: HistorySnapshot) => void, timeoutMs = 8000) {
    this.seconds = seconds; this.load = load; this.changed = changed; this.timeoutMs = timeoutMs
  }

  start(before: string | null) { this.fetch({ direction: 'initial', before }) }
  dispose() { this.disposed = true; this.cancel(); this.pending = 0 }
  private emit() { if (!this.disposed) { this.snapshot = { ...this.snapshot }; this.changed(this.snapshot) } }
  private cancel() {
    if (this.active) { clearTimeout(this.active.timer); this.active.controller.abort(); this.active = null }
    this.snapshot.loading = null
  }
  private end() {
    const { page, anchor } = this.snapshot
    if (!page || !anchor) return page?.candles.length ?? 0
    const index = page.candles.findIndex(c => Date.parse(c.startedAt) > Date.parse(anchor))
    return index < 0 ? page.candles.length : index
  }
  private floor() { return Math.floor(Date.parse(this.snapshot.page!.startUtc) / (this.seconds * 1000)) * this.seconds * 1000 }
  private hasOlder() {
    const page = this.snapshot.page
    return Boolean(page?.candles.length && Date.parse(page.candles[0].startedAt) > this.floor())
  }
  private hasNewer() {
    const page = this.snapshot.page
    return Boolean(page?.candles.length && Date.parse(page.candles.at(-1)!.startedAt) + this.seconds * 1000 < Date.parse(page.endUtc))
  }
  setCount(count: number) {
    const next = Math.min(1200, Math.max(12, Math.round(count)))
    const outward = next > this.count
    this.count = next
    if (outward) {
      if (this.direction !== 'older') {
        this.pending = 0
        if (this.active && this.active.query.direction === 'newer') { this.cancel(); this.emit() }
      }
      this.demanded = true; this.direction = 'older'; this.pump()
    }
  }
  pan(steps: number) {
    if (!steps || !this.snapshot.page?.candles.length) return
    const direction = steps < 0 ? 'older' : 'newer'
    if (direction !== this.direction) {
      this.pending = 0
      if (this.active && this.active.query.direction !== 'initial') this.cancel()
    }
    this.direction = direction
    this.demanded = true
    // At most one visible window of clamped input, not an unbounded gesture queue.
    this.pending += Math.trunc(steps)
    this.move()
    // Bound only unconsumed input; already-loaded movement is not truncated.
    this.pending = Math.max(-this.count, Math.min(this.count, this.pending))
    this.emit(); this.pump()
  }
  private move() {
    const page = this.snapshot.page
    if (!page?.candles.length || !this.pending) return
    const end = this.end()
    // A short date entry or outward zoom may leave fewer rows behind the anchor.
    // Clamp older travel there, but never fill that gap with unrequested newer steps.
    const minimum = Math.min(end, this.count + warmup(page))
    const next = Math.max(minimum, Math.min(page.candles.length, end + this.pending))
    const moved = this.pending < 0 ? Math.min(0, next - end) : Math.max(0, next - end)
    this.snapshot.anchor = page.candles[end + moved - 1].startedAt
    this.pending -= moved
    if ((!this.hasOlder() && this.pending < 0) || (!this.hasNewer() && this.pending > 0)) this.pending = 0
  }
  private pump() {
    const page = this.snapshot.page
    if (this.disposed || this.active || this.snapshot.failure || !this.demanded || !page?.candles.length) return
    const end = this.end()
    if (this.direction === 'older' && this.hasOlder() && end - this.count - MAX_WARMUP <= HISTORY_EDGE_MARGIN) {
      this.fetch({ direction: 'older', before: page.nextBefore ?? page.candles[0].startedAt })
    } else if (this.direction === 'newer' && this.hasNewer() && page.candles.length - end <= HISTORY_EDGE_MARGIN) {
      const top = Math.min(Date.parse(page.endUtc), Date.parse(page.candles.at(-1)!.startedAt) + 301 * this.seconds * 1000)
      this.fetch({ direction: 'newer', before: new Date(top).toISOString() })
    }
  }
  retry() {
    const failure = this.snapshot.failure
    if (!failure || this.active || failure.publicationChanged) return
    this.snapshot.failure = null
    this.fetch({ direction: failure.direction, before: failure.before })
  }
  private validate(page: HistoryPage, query: HistoryQuery) {
    if (page?.source !== 'Synthetic demo history' || !Array.isArray(page.candles) || page.candles.length > 300 ||
      !page.version || !Number.isFinite(Date.parse(page.listedAt)) || !Number.isFinite(Date.parse(page.startUtc)) || !Number.isFinite(Date.parse(page.endUtc)) ||
      Date.parse(page.startUtc) >= Date.parse(page.endUtc)) throw Error('Unexpected synthetic history response.')
    const pinned = this.snapshot.page
    if (pinned && (page.version !== pinned.version || page.startUtc !== pinned.startUtc || page.endUtc !== pinned.endUtc || page.listedAt !== pinned.listedAt)) {
      throw Error('Synthetic publication changed. Reload history to continue.')
    }
    const step = this.seconds * 1000, floor = Math.floor(Date.parse(page.startUtc) / step) * step
    let previous: number | null = null
    for (const candle of page.candles) {
      const time = Date.parse(candle.startedAt)
      if (!Number.isFinite(time) || time % step || time < floor || time >= Date.parse(page.endUtc) ||
        (previous !== null && time - previous !== step) || (query.before && time >= Date.parse(query.before))) {
        throw Error('Synthetic history did not return contiguous buckets.')
      }
      previous = time
    }
    const first = page.candles[0]?.startedAt
    if ((first && Date.parse(first) > floor && !page.nextBefore) ||
      (page.nextBefore && (!first || Date.parse(page.nextBefore) !== Date.parse(first) || Date.parse(first) <= floor))) {
      throw Error('Synthetic history returned an invalid cursor.')
    }
  }
  private accept(page: HistoryPage, query: HistoryQuery) {
    this.validate(page, query)
    const old = this.snapshot.page
    if (old && query.direction !== 'initial') {
      const edge = Date.parse(query.direction === 'older' ? old.candles[0].startedAt : old.candles.at(-1)!.startedAt)
      const added = page.candles.filter(c => query.direction === 'older' ? Date.parse(c.startedAt) < edge : Date.parse(c.startedAt) > edge)
      if (!added.length || (query.direction === 'older' ? edge - Date.parse(added.at(-1)!.startedAt) : Date.parse(added[0].startedAt) - edge) !== this.seconds * 1000) {
        throw Error('Synthetic history made no contiguous progress. Retry to continue.')
      }
      this.snapshot.page = mergeHistoryPages([old, { ...page, candles: added }])
    } else {
      this.snapshot.page = page
      this.snapshot.anchor = page.candles.at(-1)?.startedAt ?? null
    }
    this.move()
    this.trim(query.direction)
  }
  private trim(direction: HistoryQuery['direction']) {
    const page = this.snapshot.page!
    const extra = page.candles.length - MAX_HISTORY_CANDLES
    if (extra <= 0) return
    const end = this.end(), protectedStart = Math.max(0, end - this.count - MAX_WARMUP)
    // Split pages: never discard any visible candle or its preceding closes.
    const fromLeft = direction === 'newer' ? Math.min(extra, protectedStart) : Math.max(0, extra - (page.candles.length - end))
    const fromRight = extra - fromLeft
    if (fromLeft > protectedStart || fromRight > page.candles.length - end) throw Error('Synthetic cache cannot protect the viewport.')
    const candles = page.candles.slice(fromLeft, fromRight ? -fromRight : undefined)
    this.snapshot.page = { ...page, candles, nextBefore: fromLeft ? candles[0].startedAt : page.nextBefore }
  }
  private fetch(query: HistoryQuery) {
    if (this.disposed || this.active) return
    const controller = new AbortController(), id = ++this.serial
    const fail = (error: unknown) => {
      if (this.disposed || this.active?.id !== id) return
      clearTimeout(this.active.timer); this.active = null
      const message = error instanceof Error ? error.message : 'Synthetic history unavailable.'
      const prefix = query.direction === 'initial' ? 'Synthetic history unavailable' : `${query.direction === 'older' ? 'Older' : 'Newer'} synthetic history unavailable`
      this.snapshot.failure = { ...query, message: `${prefix}: ${message}`, publicationChanged: message.includes('publication changed') }
      this.snapshot.loading = null; this.emit()
    }
    const timer = setTimeout(() => { controller.abort(); fail(Error('Request timed out.')) }, this.timeoutMs)
    this.active = { id, query, controller, timer }
    this.snapshot.loading = query.direction; this.emit()
    Promise.resolve().then(() => {
      if (controller.signal.aborted) throw Error('Obsolete history request.')
      return this.load(query.before, controller.signal)
    }).then(page => {
      if (this.disposed || this.active?.id !== id) return
      this.accept(page, query)
      clearTimeout(timer); this.active = null; this.snapshot.loading = null
      this.emit(); this.pump()
    }).catch(fail)
  }
}
