import type { Candle } from '../../../../shared/ui/CandleChart'
import { LIVE_CANDLE_LIMIT, LIVE_INITIAL_LIMIT } from './viewport.ts'

export type CandleState = { candles: Candle[] | null; error: boolean }
type Read = (path: string, signal: AbortSignal) => Promise<Candle[]>

async function boundedRead(read: Read, path: string, deadline: number) {
  const controller = new AbortController()
  let timer: ReturnType<typeof setTimeout> | undefined
  const timeout = new Promise<never>((_, reject) => {
    timer = setTimeout(() => { controller.abort(); reject(new Error('Candle request timed out')) }, deadline)
  })
  try { return await Promise.race([read(path, controller.signal), timeout]) }
  finally { clearTimeout(timer) }
}

function mergeTail(history: Candle[], tail: Candle[], since: number, limit: number) {
  const byTime = new Map<number, Candle>()
  for (const row of [...history, ...tail]) {
    const time = Date.parse(row.startedAt)
    if (time >= since) byTime.set(time, row)
  }
  return [...byTime.entries()].sort(([a], [b]) => a - b).slice(-limit).map(([, row]) => row)
}

export function candleFeed(read: Read, delay: number, deadline = 8000) {
  const pending = new Map<string, Promise<Candle[]>>()
  return (stockId: number, seconds: number, notify: (state: CandleState) => void, budget = LIVE_INITIAL_LIMIT) => {
    const historySize = Math.min(LIVE_CANDLE_LIMIT, Math.max(1, Math.floor(budget)))
    const bucketMs = seconds * 1000
    let lastBucket: number | null = null
    let active = true, candles: Candle[] | null = null
    let timer: ReturnType<typeof setTimeout>
    async function poll() {
      const bucket = Math.floor(Date.now() / bucketMs)
      // Re-read the open bucket and its neighbor, plus any missed since the last success.
      const count = lastBucket === null || bucket < lastBucket ? historySize : Math.min(historySize, bucket - lastBucket + 2)
      const path = `/market/stocks/${stockId}/candles?seconds=${seconds}&count=${count}${count > 300 ? '&deep=true' : ''}`
      let error = false
      try {
        let result = pending.get(path)
        if (!result) {
          result = boundedRead(read, path, deadline).finally(() => pending.delete(path))
          pending.set(path, result)
        }
        const batch = await result
        if (!Array.isArray(batch)) throw Error('Unexpected candle response')
        candles = count === historySize ? batch : mergeTail(candles ?? [], batch, (bucket - historySize + 1) * bucketMs, historySize)
        lastBucket = bucket
      } catch { error = true }
      if (active) {
        notify({ candles, error })
        timer = setTimeout(poll, delay)
      }
    }
    void poll()
    return () => { active = false; clearTimeout(timer) }
  }
}
