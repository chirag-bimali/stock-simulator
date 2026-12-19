// A candlestick chart drawn with plain SVG.
// Each candle shows the open, high, low and close price for one short slice of time.
// Green means the price ended higher than it started, red means it ended lower.

export interface Candle {
  startedAt: string
  open: number
  high: number
  low: number
  close: number
  volume: number
}

function shortTime(iso: string): string {
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return ''
  return date.toLocaleTimeString('en-GB', { hour12: false })
}

export function CandleChart({ candles }: { candles: Candle[] }) {
  if (candles.length < 2) {
    return <p className="py-6 text-center text-sm text-gray-400">Waiting for candles to form...</p>
  }

  const width = 560
  const height = 260
  const padLeft = 52
  const padRight = 10
  const padTop = 10
  const padBottom = 22
  const plotWidth = width - padLeft - padRight
  const plotHeight = height - padTop - padBottom

  // The top 70% of the plot holds the candles; the bottom 30% holds the volume bars.
  const candleAreaHeight = plotHeight * 0.7
  const volumeTop = padTop + candleAreaHeight + 10
  const volumeAreaHeight = plotHeight - candleAreaHeight - 10

  const highest = Math.max(...candles.map((c) => c.high))
  const lowest = Math.min(...candles.map((c) => c.low))
  const priceSpan = highest - lowest || 1
  const maxVolume = Math.max(...candles.map((c) => c.volume), 1)

  const yPrice = (price: number) =>
    padTop + (1 - (price - lowest) / priceSpan) * candleAreaHeight

  const step = plotWidth / candles.length
  const bodyWidth = Math.max(2, Math.min(10, step * 0.65))

  // Price grid lines at the bottom, middle and top of the candle area.
  const gridPrices = [lowest, lowest + priceSpan / 2, highest]

  return (
    <div>
      <svg viewBox={`0 0 ${width} ${height}`} className="w-full h-64">
        {/* Price grid lines with labels on the left */}
        {gridPrices.map((price) => (
          <g key={price}>
            <line x1={padLeft} x2={width - padRight} y1={yPrice(price)} y2={yPrice(price)} stroke="#eef0f3" strokeWidth="1" />
            <text x={padLeft - 6} y={yPrice(price) + 3} textAnchor="end" fontSize="10" fill="#6b7280">
              {price.toFixed(1)}
            </text>
          </g>
        ))}

        {/* Candles */}
        {candles.map((candle, index) => {
          const xCenter = padLeft + (index + 0.5) * step
          const rising = candle.close >= candle.open
          const color = rising ? '#15803d' : '#b91c1c'
          const bodyTop = Math.min(yPrice(candle.open), yPrice(candle.close))
          const bodyBottom = Math.max(yPrice(candle.open), yPrice(candle.close))
          const bodyHeight = Math.max(1, bodyBottom - bodyTop)

          // Volume bar height, scaled to the tallest volume in view.
          const volumeHeight = (candle.volume / maxVolume) * volumeAreaHeight

          return (
            <g key={candle.startedAt}>
              {/* The thin wick shows the high and low */}
              <line x1={xCenter} x2={xCenter} y1={yPrice(candle.high)} y2={yPrice(candle.low)} stroke={color} strokeWidth="1" />
              {/* The body shows the open and close */}
              <rect x={xCenter - bodyWidth / 2} y={bodyTop} width={bodyWidth} height={bodyHeight} fill={color} />
              {/* Volume bar at the bottom */}
              {candle.volume > 0 && (
                <rect
                  x={xCenter - bodyWidth / 2}
                  y={volumeTop + volumeAreaHeight - volumeHeight}
                  width={bodyWidth}
                  height={volumeHeight}
                  fill={color}
                  opacity="0.25"
                />
              )}
            </g>
          )
        })}

        {/* Time labels: start and end of the visible window */}
        <text x={padLeft} y={height - 6} fontSize="10" fill="#6b7280">{shortTime(candles[0].startedAt)}</text>
        <text x={width - padRight} y={height - 6} fontSize="10" fill="#6b7280" textAnchor="end">
          {shortTime(candles[candles.length - 1].startedAt)}
        </text>
      </svg>

      <div className="mt-1 flex justify-between text-xs text-gray-500">
        <span>Low {lowest.toFixed(2)}</span>
        <span>High {highest.toFixed(2)}</span>
      </div>
    </div>
  )
}
