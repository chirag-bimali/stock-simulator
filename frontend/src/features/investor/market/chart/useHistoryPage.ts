import { useEffect, useMemo, useState } from 'react'
import { ApiError, request } from '../../../../shared/api/client'
import { MAX_SYNTHETIC_PAGES, mergeHistoryPages, olderHistoryCursor, syntheticHistoryPath, syntheticHistoryRequested, type HistoryPage } from './history'
import { SYNTHETIC_CANDLE_LIMIT } from './viewport'

interface OlderError { cursor: string; message: string; retry: number }
interface LoadedHistory { key: string; pages: HistoryPage[]; error?: string; olderError?: OlderError | null }

export function useHistoryPage(stockId: number, symbol: string, seconds: number, enabled: boolean, before: string | null,
  visibleCount = 0, anchor: string | null = null) {
  const [attempt, setAttempt] = useState(0)
  const [olderRetry, setOlderRetry] = useState(0)
  const [state, setState] = useState<LoadedHistory | null>(null)
  const query = new URLSearchParams({ seconds: String(seconds), limit: '300' })
  if (before) query.set('before', before)
  const path = syntheticHistoryRequested(enabled, symbol) ? syntheticHistoryPath(stockId, symbol, query) : null
  const key = `${path ?? ''}/${attempt}`
  useEffect(() => {
    if (!enabled || !path) return
    let active = true
    const controller = new AbortController()
    const timer = setTimeout(() => controller.abort(), 8000)
    request<HistoryPage>(path, { signal: controller.signal }).then(page => {
      if (page?.source !== 'Synthetic demo history' || !Array.isArray(page.candles)) throw Error('Unexpected candle source')
      if (active) setState({ key, pages: [page] })
    }).catch(error => {
      if (active) setState({ key, pages: [], error: error instanceof ApiError && error.status === 503
        ? 'Synthetic history unavailable: this listing’s history has not been published.' : 'Synthetic history unavailable.' })
    }).finally(() => clearTimeout(timer))
    return () => { active = false; controller.abort(); clearTimeout(timer) }
  }, [enabled, path, key])
  const current = enabled && path && state?.key === key ? state : null
  const merged = useMemo(() => current ? mergeHistoryPages(current.pages) : null, [current])
  const cursor = current ? olderHistoryCursor(current.pages, Math.round(visibleCount), SYNTHETIC_CANDLE_LIMIT, MAX_SYNTHETIC_PAGES, anchor) : null
  useEffect(() => {
    if (!enabled || !path || !cursor || !current) return
    if (current.olderError?.cursor === cursor && current.olderError.retry === olderRetry) return
    let active = true
    const controller = new AbortController()
    const timer = setTimeout(() => controller.abort(), 8000)
    const olderQuery = new URLSearchParams({ seconds: String(seconds), limit: '300', before: cursor })
    const olderPath = syntheticHistoryPath(stockId, symbol, olderQuery)
    if (!olderPath) return
    request<HistoryPage>(olderPath, { signal: controller.signal }).then(page => {
      if (page?.source !== 'Synthetic demo history' || !Array.isArray(page.candles) || !page.candles.length)
        throw Error('Unexpected candle source')
      if (!active) return
      setState(previous => {
        if (!previous || previous.key !== key || previous.pages.length >= MAX_SYNTHETIC_PAGES) return previous
        if (previous.pages.some(p => p.candles[0]?.startedAt === page.candles[0].startedAt)) return previous
        return { ...previous, pages: [...previous.pages, page], olderError: null }
      })
    }).catch(error => {
      if (!active) return
      setState(previous => {
        if (!previous || previous.key !== key) return previous
        return { ...previous, olderError: {
          cursor, retry: olderRetry,
          message: error instanceof ApiError && error.status === 503
            ? 'Older synthetic history unavailable: this listing’s history has not been published.' : 'Older synthetic history unavailable.',
        } }
      })
    }).finally(() => clearTimeout(timer))
    return () => { active = false; controller.abort(); clearTimeout(timer) }
  }, [enabled, path, cursor, current, key, olderRetry, seconds, stockId, symbol])
  return {
    page: merged, error: current?.error, olderError: current?.olderError ?? null,
    retry: () => setAttempt(n => n+1), retryOlder: () => setOlderRetry(n => n+1),
    clear: () => { setState(null); setOlderRetry(0) },
  }
}
