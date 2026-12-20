import test from 'node:test'
import assert from 'node:assert/strict'

import { indicators } from '../src/features/investor/market/chart/indicators.ts'
test('SMA and EMA-seeded MACD leave warmup gaps and align signal to the ninth MACD', () => {
  assert.equal(typeof indicators, 'function', 'indicator calculation is available')
  const rows = indicators(Array.from({ length: 44 }, (_, i) => i + 1))
  assert.equal(rows[12].sma, null); assert.equal(rows[13].sma, 7.5)
  assert.equal(rows[24].macd, null); assert.equal(rows[25].macd, 7)
  assert.equal(rows[32].signal, null); assert.equal(rows[33].signal, 7)
  assert.equal(rows[33].histogram, 0)
})
test('Wilder RSI smooths close-to-close changes, handles flat and one-sided prices', () => {
  const closes = Array.from({ length: 15 }, (_, i) => 100 + i)
  const rows = indicators([...closes, 101, 114]); assert.equal(rows[13].rsi, null)
  assert.equal(rows[14].rsi, 100); assert.equal(rows[15].rsi, 50)
  assert.ok(Math.abs(rows[16].rsi - 67.5) < 1e-8)
  assert.equal(indicators(closes.reverse()).at(-1).rsi, 0)
  assert.equal(indicators(Array(15).fill(10)).at(-1).rsi, 50)
})
