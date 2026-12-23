import { useCallback, useEffect, useState } from 'react'
import { request } from '../../../../shared/api/client'
import { ExecutedHistoryRequests, type ExecutedHistorySnapshot, type ExecutedRangeRequest } from './executedHistory'

const initial: ExecutedHistorySnapshot = { key: null, page: null, loading: false, error: null }

export function useExecutedHistory(enabled: boolean, stockId: number, seconds: number, count: number, before: string) {
  const [snapshot, setSnapshot] = useState(initial)
  const [history] = useState(() => new ExecutedHistoryRequests(
    (query: ExecutedRangeRequest, signal: AbortSignal) => {
      const params = new URLSearchParams({ seconds: String(query.seconds), count: String(query.count), before: query.before })
      return request<unknown>(`/market/stocks/${query.stockId}/candle-history?${params}`, { signal })
    },
    setSnapshot,
  ))

  useEffect(() => {
    history.set(enabled ? { stockId, seconds, count, before } : null)
  }, [before, count, enabled, history, seconds, stockId])

  useEffect(() => () => history.cancel(), [history])

  const retry = useCallback(() => history.retry(), [history])
  return { snapshot, retry }
}
