import { useEffect, useRef, useState } from 'react'
import { ApiError, request } from '../../../../shared/api/client'
import { SyntheticHistory, syntheticHistoryPath, syntheticHistoryRequested, type HistoryPage, type HistorySnapshot } from './history'

const empty: HistorySnapshot = { page: null, anchor: null, loading: null, failure: null }

export function useHistoryPage(stockId: number, symbol: string, seconds: number, enabled: boolean, before: string | null,
  visibleCount = 72) {
  const [generation, setGeneration] = useState(0)
  const normalizedSymbol = symbol.trim().toUpperCase()
  const allowed = syntheticHistoryRequested(enabled, normalizedSymbol)
  const key = JSON.stringify([stockId, normalizedSymbol, seconds, allowed, before, generation])
  const [state, setState] = useState<{ key: string; value: HistorySnapshot } | null>(null)
  const controller = useRef<{ key: string; value: SyntheticHistory } | null>(null)
  useEffect(() => {
    if (!allowed) return
    const history = new SyntheticHistory(seconds, async (cursor, signal) => {
      const query = new URLSearchParams({ seconds: String(seconds), limit: '300' })
      if (cursor) query.set('before', cursor)
      const path = syntheticHistoryPath(stockId, normalizedSymbol, query)!
      try { return await request<HistoryPage>(path, { signal }) }
      catch (error) {
        if (error instanceof ApiError && error.status === 503) throw Error('This listing’s history has not been published.')
        throw error
      }
    }, value => setState({ key, value }))
    controller.current = { key, value: history }
    history.start(before)
    return () => { history.dispose(); if (controller.current?.value === history) controller.current = null }
  }, [allowed, before, key, normalizedSymbol, seconds, stockId])
  useEffect(() => { if (controller.current?.key === key) controller.current.value.setCount(visibleCount) }, [key, visibleCount])
  const current = allowed && state?.key === key ? state.value : empty
  const active = () => controller.current?.key === key ? controller.current.value : null
  return {
    ...current,
    error: current.failure?.direction === 'initial' ? current.failure.message : undefined,
    pan: (steps: number) => active()?.pan(steps),
    retry: () => active()?.retry(),
    clear: () => { active()?.dispose(); setGeneration(n => n + 1) },
    reload: () => { active()?.dispose(); setGeneration(n => n + 1) },
  }
}
