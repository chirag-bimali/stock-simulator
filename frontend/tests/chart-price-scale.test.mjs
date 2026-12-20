import test from 'node:test'
import assert from 'node:assert/strict'
import { MIN_PRICE_SCALE, MAX_PRICE_SCALE, clampPriceScale, priceScaleRange, stepPriceScale } from '../src/features/investor/market/chart/priceScale.ts'

test('manual vertical scale stretches and compresses the automatic price range around its midpoint', () => {
  const auto = priceScaleRange(100, 200, null)
  const stretched = priceScaleRange(100, 200, 2)
  const compressed = priceScaleRange(100, 200, 0.5)
  const autoMid = (auto.low + auto.high) / 2
  assert.ok(Math.abs((stretched.low + stretched.high) / 2 - autoMid) < 1e-9)
  assert.ok(Math.abs((compressed.low + compressed.high) / 2 - autoMid) < 1e-9)
  assert.ok(stretched.high - stretched.low < auto.high - auto.low)
  assert.ok(compressed.high - compressed.low > auto.high - auto.low)
  assert.equal(priceScaleRange(100, 200, 1).low, auto.low)
  assert.equal(priceScaleRange(100, 200, 1).high, auto.high)
})

test('vertical scale clamps manual factors and keeps a flat price range finite', () => {
  assert.equal(clampPriceScale(100), MAX_PRICE_SCALE)
  assert.equal(clampPriceScale(0.0001), MIN_PRICE_SCALE)
  assert.equal(clampPriceScale(1.5), 1.5)
  const flat = priceScaleRange(19, 19, 3)
  assert.ok(Number.isFinite(flat.low) && Number.isFinite(flat.high))
  assert.ok(flat.high > flat.low)
})

test('price step moves one axis-key step from auto or manual and clamps at both limits', () => {
  assert.ok(Math.abs(stepPriceScale(null, 1) - 1.1) < 1e-12)
  assert.ok(Math.abs(stepPriceScale(null, -1) - 1 / 1.1) < 1e-12)
  assert.ok(Math.abs(stepPriceScale(2, 1) - 2.2) < 1e-12)
  assert.ok(Math.abs(stepPriceScale(2, -1) - 2 / 1.1) < 1e-12)
  assert.equal(stepPriceScale(MAX_PRICE_SCALE, 1), MAX_PRICE_SCALE)
  assert.equal(stepPriceScale(MIN_PRICE_SCALE, -1), MIN_PRICE_SCALE)
  assert.equal(stepPriceScale(MAX_PRICE_SCALE / 1.05, 1), MAX_PRICE_SCALE)
  assert.equal(stepPriceScale(MIN_PRICE_SCALE * 1.05, -1), MIN_PRICE_SCALE)
})
