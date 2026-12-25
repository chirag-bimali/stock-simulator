import type { Candle } from '../../../../shared/ui/CandleChart'

export interface ExecutedCandleRange {
  startUtc: string
  endUtc: string
  candles: Candle[]
  previousTradeBucketUtc: string | null
}

export interface ExecutedRangeRequest {
  stockId: number
  seconds: number
  count: number
  before: string
}

export interface ExecutedHistorySnapshot {
  key: string | null
  page: ExecutedCandleRange | null
  loading: boolean
  error: string | null
}

type RangeLoader = (request: ExecutedRangeRequest, signal: AbortSignal) => Promise<unknown>
const intervals = new Set([30, 60, 300, 900, 1800, 3600, 14400, 86400])
const boundaryMs = (value: string, seconds: number) => {
  const time = Date.parse(value)
  if (!Number.isFinite(time) || time % (seconds * 1000) !== 0) throw new Error('Invalid UTC candle boundary.')
  return time
}

export function createExecutedSlots(endUtc: string, count: number, seconds: number) {
  if (!intervals.has(seconds) || !Number.isInteger(count) || count < 1 || count > 1200) {
    throw new Error('Invalid executed candle range.')
  }
  const end = boundaryMs(endUtc, seconds), step = seconds * 1000
  const start = end - count * step
  if (!Number.isFinite(start) || start < -8.64e15) throw new Error('Executed candle range is outside the UTC date range.')
  return Array.from({ length: count }, (_, index) => new Date(start + index * step).toISOString())
}

export function validateExecutedRange(value: unknown, request: ExecutedRangeRequest): ExecutedCandleRange {
  if (!value || typeof value !== 'object') throw new Error('Unexpected executed candle response.')
  const page = value as Partial<ExecutedCandleRange>
  const step = request.seconds * 1000
  const end = boundaryMs(request.before, request.seconds)
  if (!intervals.has(request.seconds) || !Number.isInteger(request.count) || request.count < 1 || request.count > 1200 ||
    boundaryMs(page.endUtc ?? '', request.seconds) !== end ||
    boundaryMs(page.startUtc ?? '', request.seconds) !== end - request.count * step ||
    !Array.isArray(page.candles) || page.candles.length > request.count) {
    throw new Error('Unexpected executed candle range.')
  }
  let previous: number | null = null
  for (const candle of page.candles) {
    const time = boundaryMs(candle.startedAt, request.seconds)
    if (time < end - request.count * step || time >= end || (previous !== null && time <= previous)) {
      throw new Error('Executed candles must be unique, ordered, and inside the exclusive range.')
    }
    previous = time
  }
  if (page.previousTradeBucketUtc !== null) {
    const prior = boundaryMs(page.previousTradeBucketUtc ?? '', request.seconds)
    if (prior >= end - request.count * step) throw new Error('Invalid previous executed trade cursor.')
  }
  return page as ExecutedCandleRange
}

export function earlierTradeEnd(page: Pick<ExecutedCandleRange, 'previousTradeBucketUtc'>, seconds: number) {
  if (!page.previousTradeBucketUtc) return null
  const step = seconds * 1000
  return new Date(boundaryMs(page.previousTradeBucketUtc, seconds) + step).toISOString()
}

export function mergeExecutedCandles(history: Candle[], live: Candle[]) {
  const byTime = new Map<number, Candle>()
  for (const candle of history) byTime.set(Date.parse(candle.startedAt), candle)
  for (const candle of live) byTime.set(Date.parse(candle.startedAt), candle)
  return [...byTime.entries()].sort(([a], [b]) => a - b).map(([, candle]) => candle)
}

const requestKey = (request: ExecutedRangeRequest) =>
  `${request.stockId}:${request.seconds}:${request.count}:${request.before}`

// Owns only bounded, time-range requests. The live polling feed has a separate cache.
export class ExecutedHistoryRequests {
  snapshot: ExecutedHistorySnapshot = { key: null, page: null, loading: false, error: null }
  private readonly cache = new Map<string, ExecutedCandleRange>()
  private active: { key: string; id: number; controller: AbortController; timer: ReturnType<typeof setTimeout> } | null = null
  private currentKey: string | null = null
  private currentRequest: ExecutedRangeRequest | null = null
  private serial = 0
  private disposed = false
  private readonly load: RangeLoader
  private readonly changed: (snapshot: ExecutedHistorySnapshot) => void
  private readonly debounceMs: number
  private readonly maxCache: number

  constructor(load: RangeLoader, changed: (snapshot: ExecutedHistorySnapshot) => void, debounceMs = 100, maxCache = 8) {
    this.load = load
    this.changed = changed
    this.debounceMs = debounceMs
    this.maxCache = maxCache
  }

  private emit() {
    if (!this.disposed) {
      this.snapshot = { ...this.snapshot }
      this.changed(this.snapshot)
    }
  }

  private cancelActive() {
    if (this.active) {
      clearTimeout(this.active.timer)
      this.active.controller.abort()
      this.active = null
    }
  }

  cancel() {
    if (this.disposed) return
    this.cancelActive()
    this.currentRequest = null
    this.currentKey = null
    this.snapshot = { key: null, page: null, loading: false, error: null }
  }

  set(request: ExecutedRangeRequest | null) {
    if (this.disposed) return
    if (!request) {
      this.cancel()
      this.emit()
      return
    }

    const key = requestKey(request)
    if (key === this.currentKey) return
    this.cancelActive()
    this.currentKey = key
    this.currentRequest = request
    const cached = this.cache.get(key)
    if (cached) {
      this.cache.delete(key)
      this.cache.set(key, cached)
      this.snapshot = { key, page: cached, loading: false, error: null }
      this.emit()
      return
    }

    const id = ++this.serial, controller = new AbortController()
    const timer = setTimeout(() => {
      void Promise.resolve().then(() => this.load(request, controller.signal)).then(value => {
        if (this.disposed || controller.signal.aborted || this.active?.id !== id) return
        const page = validateExecutedRange(value, request)
        this.cache.set(key, page)
        while (this.cache.size > this.maxCache) this.cache.delete(this.cache.keys().next().value!)
        this.active = null
        this.snapshot = { key, page, loading: false, error: null }
        this.emit()
      }).catch(error => {
        if (this.disposed || controller.signal.aborted || this.active?.id !== id) return
        this.active = null
        this.snapshot = { key, page: null, loading: false,
          error: error instanceof Error ? error.message : 'Executed candle history is unavailable.' }
        this.emit()
      })
    }, Math.max(0, this.debounceMs))
    this.active = { key, id, controller, timer }
    this.snapshot = { key, page: null, loading: true, error: null }
    this.emit()
  }

  retry() {
    if (!this.currentRequest || this.disposed) return
    this.cache.delete(requestKey(this.currentRequest))
    this.currentKey = null
    this.set(this.currentRequest)
  }

  dispose() {
    if (this.disposed) return
    this.disposed = true
    this.cancelActive()
    this.currentRequest = null
    this.currentKey = null
  }
}
