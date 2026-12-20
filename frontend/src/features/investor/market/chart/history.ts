import type { Candle } from '../../../../shared/ui/CandleChart'

export interface HistoryPage {
  source: 'Synthetic demo history'; candles: Candle[]; startUtc: string; endUtc: string
  nextBefore: string | null; listedAt: string; version: string
}

const dayMs = 86_400_000, nptOffset = 345 * 60_000
export const MAX_WARMUP = 60
export const MAX_SYNTHETIC_PAGES = 5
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

// Older pages are fetched only while the visible candles plus indicator warmup
// are not covered yet. The page cap keeps zoomed-out rendering bounded.
export function olderHistoryCursor(pages: HistoryPage[], visibleCount: number, maxVisible = 1200,
  maxPages = MAX_SYNTHETIC_PAGES, anchor: string | null = null): string | null {
  if (!pages.length || pages.length >= maxPages) return null
  const startOf = (page: HistoryPage) => page.candles.length ? Date.parse(page.candles[0].startedAt) : Infinity
  const oldest = pages.reduce((a, b) => startOf(b) < startOf(a) ? b : a)
  if (!oldest.nextBefore) return null
  const limit = anchor === null ? Infinity : Date.parse(anchor)
  const times = new Set<number>()
  for (const page of pages) for (const candle of page.candles) {
    const time = Date.parse(candle.startedAt)
    if (time <= limit) times.add(time)
  }
  const required = Math.min(Math.max(0, visibleCount), maxVisible) + MAX_WARMUP
  return times.size < required ? oldest.nextBefore : null
}

// Reserve preceding closes for indicators even when the user pans to the page edge.
// At the publication floor there are no preceding closes; show natural warmup gaps.
export const warmup = (page: HistoryPage | null) => page?.nextBefore ? Math.min(MAX_WARMUP, Math.max(0, page.candles.length - 1)) : 0
