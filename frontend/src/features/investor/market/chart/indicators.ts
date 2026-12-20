// An EMA starts at its first complete simple average, not the first price.
function ema(period: number) {
  let count = 0, sum = 0, value = 0
  return (price: number) => {
    if (++count <= period) {
      sum += price
      if (count < period) return null
      value = sum / period
    } else value += (price - value) * 2 / (period + 1)
    return value
  }
}

export function indicators(closes: number[]) {
  const fast = ema(12), slow = ema(26), smooth = ema(9)
  let total = 0, gain = 0, loss = 0
  return closes.map((close, i) => {
    total += close - (i >= 14 ? closes[i - 14] : 0)
    const change = i ? close - closes[i - 1] : 0
    const up = Math.max(0, change), down = Math.max(0, -change)
    if (i <= 14) {
      gain += up / 14
      loss += down / 14
    } else {
      gain = (13 * gain + up) / 14
      loss = (13 * loss + down) / 14
    }
    const a = fast(close), b = slow(close)
    const macd = a === null || b === null ? null : a - b
    const signal = macd === null ? null : smooth(macd)
    return { sma: i < 13 ? null : total / 14,
      rsi: i < 14 ? null : loss === 0 ? (gain === 0 ? 50 : 100) : 100 * gain / (gain + loss),
      macd, signal, histogram: macd === null || signal === null ? null : macd - signal }
  })
}
