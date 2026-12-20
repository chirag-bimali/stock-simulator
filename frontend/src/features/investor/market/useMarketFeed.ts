import { useEffect, useRef, useState } from 'react'
import { request } from '../../../shared/api/client'
import { createFeed, empty, type Snapshot } from './feed'

export function useMarketFeed<T>(path: string | null) {
  const [snapshot, setSnapshot] = useState<{path: string; state: Snapshot<T>} | null>(null)
  const refresh = useRef<() => void>(() => {})
  useEffect(() => {
    if (!path) return
    const feed = createFeed(() => request<T>(path, {signal:AbortSignal.timeout(12000)}), state => setSnapshot({path, state}))
    refresh.current = feed.refresh
    queueMicrotask(feed.poll)
    const timer = window.setInterval(feed.poll, 4000)
    return () => { feed.stop(); clearInterval(timer) }
  }, [path])
  return { ...(snapshot?.path === path ? snapshot.state : empty<T>()), refresh: () => refresh.current() }
}
