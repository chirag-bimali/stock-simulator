import { useCallback, useEffect, useRef, useState } from 'react'
import { api } from '../../shared/api/client'

/**
 * Loads data for a screen and keeps it fresh by reloading every few seconds.
 * Returns the data, any error, and a way to load again by hand after a user action.
 *
 * everyMs = 0 means "load once and stop" (no timer).
 */
export function useLiveData<T>(path: string, everyMs = 5000) {
  const [data, setData] = useState<T | null>(null)
  const [error, setError] = useState('')
  const [loading, setLoading] = useState(true)

  // The load that is currently running, if any. A new load waits for it instead of
  // piling more requests on top when the server is slow.
  const pending = useRef<Promise<void> | null>(null)

  const reload = useCallback(async () => {
    if (pending.current) await pending.current

    const load = (async () => {
      try {
        const fresh = await api.get<T>(path)
        setData(fresh)
        setError('')
      } catch (problem) {
        setError(problem instanceof Error ? problem.message : 'Could not load data.')
      } finally {
        setLoading(false)
      }
    })()

    pending.current = load
    await load
  }, [path])

  useEffect(() => {
    // A new screen (or a new path) starts fresh: show the loading line instead of the
    // previous screen's data (or an empty list that looks like zeros).
    setData(null)
    setLoading(true)
    reload()

    // everyMs = 0: this screen only loads once, so no timer is started.
    if (everyMs <= 0) return
    const timer = setInterval(reload, everyMs)
    return () => clearInterval(timer)
  }, [reload, everyMs])

  return { data, error, loading, reload }
}
