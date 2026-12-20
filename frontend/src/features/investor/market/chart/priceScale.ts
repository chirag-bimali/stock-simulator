export const MIN_PRICE_SCALE = 0.25
export const MAX_PRICE_SCALE = 8

export function clampPriceScale(scale: number) {
  return Math.min(MAX_PRICE_SCALE, Math.max(MIN_PRICE_SCALE, scale))
}

// One axis-key / button step: 10% stretch or compress from the current scale.
export function stepPriceScale(scale: number | null, direction: 1 | -1) {
  return clampPriceScale((scale ?? 1) * (direction > 0 ? 1.1 : 1 / 1.1))
}

// Automatic fit includes a small visual padding. A manual scale stretches or
// compresses that range around its midpoint without touching horizontal zoom.
export function priceScaleRange(low: number, high: number, manualScale: number | null) {
  const pad = (high - low) * 0.04 || Math.max(0.01, Math.abs(high) * 0.001)
  let lower = low - pad, upper = high + pad
  if (manualScale !== null) {
    const factor = clampPriceScale(manualScale)
    const middle = (lower + upper) / 2
    const half = (upper - lower) / 2 / factor
    lower = middle - half
    upper = middle + half
  }
  return { low: lower, high: upper }
}
