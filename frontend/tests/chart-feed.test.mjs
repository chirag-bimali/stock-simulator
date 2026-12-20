import test from 'node:test'
import assert from 'node:assert/strict'
import { candleFeed } from '../src/features/investor/market/chart/feed.ts'

const tick = () => new Promise(resolve => setImmediate(resolve))
const minute = 60_000, midnight = Date.UTC(2026, 9, 2)
const row = (offset, close = 1) => ({ startedAt: new Date(midnight + offset * minute).toISOString(), close })

test('a hung refresh aborts, shows stale data and recovers without accepting a late result', async t => {
  t.mock.timers.enable({ apis: ['setTimeout', 'Date'], now: midnight })
  const calls = [], states = []
  const subscribe = candleFeed((path, signal) => new Promise(resolve => calls.push({ path, signal, resolve })), 4000, 8000)
  const stop = subscribe(1, 60, state => states.push(state))
  try {
    calls[0].resolve([row(0)]); await tick(); t.mock.timers.tick(4000); await tick()
    t.mock.timers.tick(8000); await tick()
    assert.deepEqual(states.at(-1), { candles: [row(0)], error: true })
    assert.ok(calls[1].signal.aborted)
    t.mock.timers.tick(4000); await tick(); calls[2].resolve([row(0, 8)]); await tick()
    calls[1].resolve([]); await tick()
    assert.deepEqual(states.at(-1), { candles: [row(0, 8)], error: false })
  } finally { stop() }
})

test('requests only changing UTC buckets, merges sparse history and caps catch-up at 300', async t => {
  t.mock.timers.enable({ apis: ['setTimeout', 'Date'], now: midnight - 2000 })
  const counts = [], states = [], batches = [[row(-300), row(-5), row(-1)], [row(-1, 2), row(0)], [], [row(3)], [row(310)]]
  const subscribe = candleFeed(async path => { counts.push(Number(new URL(path, 'https://fixture.invalid').searchParams.get('count'))); return batches.shift() }, 4000)
  const stop = subscribe(1, 60, state => states.push(state))
  try {
    await tick(); t.mock.timers.tick(4000); await tick(); t.mock.timers.tick(4000); await tick()
    t.mock.timers.tick(3 * minute); await tick(); t.mock.timers.tick(307 * minute); await tick()
    assert.deepEqual(counts, [300, 3, 2, 5, 300]); t.diagnostic(`requested counts: ${counts.join(' → ')}`)
    assert.deepEqual(states[1].candles, [row(-5), row(-1, 2), row(0)])
    assert.deepEqual(states[2].candles, [row(-5), row(-1, 2), row(0)])
    assert.deepEqual(states[3].candles, [row(-5), row(-1, 2), row(0), row(3)])
    assert.deepEqual(states[4].candles, [row(310)])
  } finally { stop() }
})
test('coalesces overlapping reads by stock and interval; ignores superseded subscriptions', async () => {
  const pending = [], received = []
  const subscribe = candleFeed(path => new Promise(resolve => pending.push({ path, resolve })), 60000)
  const old = subscribe(3, 60, () => assert.fail('obsolete response'))
  old()
  const again = subscribe(3, 60, r => received.push(r)); again()
  const stop = subscribe(3, 300, r => received.push(r))
  try {
    assert.deepEqual(pending.map(x => x.path), ['/market/stocks/3/candles?seconds=60&count=300', '/market/stocks/3/candles?seconds=300&count=300'])
    pending[1].resolve([]); await tick(); pending[0].resolve([{}]); await tick()
    assert.deepEqual(received, [{ candles: [], error: false }])
  } finally { stop() }
})
test('refresh failure keeps the last good data and later polls recover', async t => {
  t.mock.timers.enable({ apis: ['setTimeout', 'Date'], now: midnight })
  const received = [], initial = [row(0, 21)], answers = [initial, Error(), []]
  const subscribe = candleFeed(async () => { const a = answers.shift(); if (a instanceof Error) throw a; return a }, 100)
  const stop = subscribe(1, 900, r => received.push(r))
  try {
    await tick(); t.mock.timers.tick(100); await tick(); t.mock.timers.tick(300 * 900_000); await tick()
    assert.deepEqual(received, [{ candles: initial, error: false }, { candles: initial, error: true }, { candles: [], error: false }])
  } finally { stop() }
})

test('subscription history budget drives initial and catch-up limits, deep only above 300, and trims to budget', async t => {
  t.mock.timers.enable({ apis: ['setTimeout', 'Date'], now: midnight - 2000 })
  const paths = [], states = []
  const initial = Array.from({ length: 600 }, (_, i) => row(-600 + i))
  const batches = [initial, [row(0, 9)], [row(0, 10)], [row(400, 11)]]
  const subscribe = candleFeed(async path => { paths.push(path); return batches.shift() ?? [] }, 4000)
  const stop = subscribe(1, 60, state => states.push(state), 600)
  const params = path => new URL(path, 'https://fixture.invalid').searchParams
  try {
    await tick()
    assert.equal(params(paths[0]).get('count'), '600')
    assert.equal(params(paths[0]).get('deep'), 'true')
    assert.equal(states[0].candles.length, 600)
    t.mock.timers.tick(4000); await tick()
    assert.equal(params(paths[1]).get('count'), '3')
    assert.equal(params(paths[1]).has('deep'), false, 'small delta omits deep flag')
    assert.equal(states[1].candles.length, 600, 'delta merge trims to the 600 budget')
    assert.equal(states[1].candles[0].startedAt, row(-599).startedAt)
    assert.equal(states[1].candles.at(-1).close, 9)
    t.mock.timers.tick(4000); await tick()
    assert.equal(params(paths[2]).get('count'), '2')
    assert.equal(params(paths[2]).has('deep'), false)
    t.mock.timers.tick(310 * minute); await tick()
    const catchup = params(paths.at(-1))
    assert.ok(Number(catchup.get('count')) > 300 && Number(catchup.get('count')) <= 600, catchup.get('count'))
    assert.equal(catchup.get('deep'), 'true', 'large catch-up above 300 requests deep')
  } finally { stop() }
})

test('non-array candle responses report an error without erasing the last good series', async t => {
  t.mock.timers.enable({ apis: ['setTimeout', 'Date'], now: midnight })
  const received = [], initial = [row(0, 4)], answers = [initial, null, [row(0, 5)]]
  const subscribe = candleFeed(async () => answers.shift(), 100)
  const stop = subscribe(1, 60, state => received.push(state), 300)
  try {
    await tick(); t.mock.timers.tick(100); await tick(); t.mock.timers.tick(100); await tick()
    assert.deepEqual(received[0], { candles: initial, error: false })
    assert.deepEqual(received[1], { candles: initial, error: true })
    assert.deepEqual(received[2], { candles: [row(0, 5)], error: false })
  } finally { stop() }
})
