import test from 'node:test'
import assert from 'node:assert/strict'
import {
  createExecutedSlots,
  earlierTradeEnd,
  mergeExecutedCandles,
  validateExecutedRange,
  ExecutedHistoryRequests,
} from '../src/features/investor/market/chart/executedHistory.ts'

const emptyRange = {
  startUtc: '2026-12-21T22:48:00.000Z',
  endUtc: '2026-12-22T00:00:00.000Z',
  candles: [],
  previousTradeBucketUtc: '2026-12-18T06:21:00.000Z',
}

const request = (before = emptyRange.endUtc, count = 72, seconds = 60) => ({
  stockId: 8, seconds, count, before,
})
const apiIntervals = [30, 60, 300, 900, 1800, 3600, 14400, 86400]
const chartIntervals = [60, 300, 900, 1800, 3600, 14400, 86400]

function waitFor(predicate) {
  return new Promise((resolve, reject) => {
    const started = Date.now()
    const check = () => {
      if (predicate()) resolve()
      else if (Date.now() - started > 1000) reject(new Error('timed out waiting for history state'))
      else setTimeout(check, 1)
    }
    check()
  })
}

test('fixed time slots preserve empty gaps for every supported chart interval', () => {
  const end = '2026-12-22T00:00:00.000Z'
  for (const seconds of chartIntervals) {
    const slots = createExecutedSlots(end, 72, seconds)
    assert.equal(slots.length, 72, `${seconds}s has 72 fixed slots`)
    assert.equal(slots[0], new Date(Date.parse(end) - 72 * seconds * 1000).toISOString())
    assert.equal(slots.at(-1), new Date(Date.parse(end) - seconds * 1000).toISOString())
    for (let index = 1; index < slots.length; index++) {
      assert.equal(Date.parse(slots[index]) - Date.parse(slots[index - 1]), seconds * 1000)
    }
  }
  assert.equal(createExecutedSlots(end, 72, 60)[0], '2026-12-21T22:48:00.000Z')
  assert.equal(createExecutedSlots(end, 72, 300)[0], '2026-12-21T18:00:00.000Z')
})

test('executed history range validation accepts every supported API interval', () => {
  const endUtc = '2026-12-22T00:00:00.000Z'
  for (const seconds of apiIntervals) {
    const startUtc = new Date(Date.parse(endUtc) - 72 * seconds * 1000).toISOString()
    const page = { startUtc, endUtc, candles: [], previousTradeBucketUtc: null }
    assert.deepEqual(validateExecutedRange(page, request(endUtc, 72, seconds)), page, `${seconds}s API history range`)
  }
  assert.throws(() => createExecutedSlots(endUtc, 72, 31), /Invalid executed candle range/)
})

test('exclusive page boundaries are unique and unaligned or out-of-range candles are rejected', () => {
  const oneMinute = createExecutedSlots('2026-12-22T00:00:00.000Z', 72, 60)
  const priorPage = createExecutedSlots(oneMinute[0], 72, 60)
  assert.equal(priorPage.at(-1), '2026-12-21T22:47:00.000Z')
  assert.notEqual(priorPage.at(-1), oneMinute[0])

  const query = request()
  const valid = { ...emptyRange, candles: [{ startedAt: emptyRange.startUtc, open: 1, high: 1, low: 1, close: 1, volume: 1 }] }
  assert.equal(validateExecutedRange(valid, query).candles.length, 1)
  assert.throws(() => validateExecutedRange({ ...valid, candles: [{ ...valid.candles[0], startedAt: emptyRange.endUtc }] }, query), /exclusive range/)
  assert.throws(() => validateExecutedRange({ ...valid, candles: [valid.candles[0], valid.candles[0]] }, query), /exclusive range/)
  assert.throws(() => validateExecutedRange({ ...emptyRange, previousTradeBucketUtc: emptyRange.startUtc }, query), /previous executed trade cursor/)
})

test('five-minute predecessor jump targets that bucket exactly once', () => {
  const page = { ...emptyRange, previousTradeBucketUtc: '2026-12-18T06:20:00.000Z' }
  const end = earlierTradeEnd(page, 300)
  assert.equal(end, '2026-12-18T06:25:00.000Z')
  assert.equal(createExecutedSlots(end, 72, 300).at(-1), page.previousTradeBucketUtc)
})

test('the earlier-trade action makes one exclusive jump to the nearest prior bucket', () => {
  const end = earlierTradeEnd(emptyRange, 60)
  assert.equal(end, '2026-12-18T06:22:00.000Z')
  const jumped = createExecutedSlots(end, 72, 60)
  assert.equal(jumped.at(-1), emptyRange.previousTradeBucketUtc)
  assert.equal(jumped.length, 72)
  assert.equal(earlierTradeEnd({ ...emptyRange, previousTradeBucketUtc: null }, 60), null)
})

test('live tail merges only actual candles and deterministically replaces duplicate buckets', () => {
  const history = [
    { startedAt: '2026-12-18T06:20:00.000Z', close: 10 },
    { startedAt: '2026-12-18T06:21:00.000Z', close: 11 },
  ]
  const live = [
    { startedAt: '2026-12-18T06:21:00.000Z', close: 12 },
    { startedAt: '2026-12-18T06:23:00.000Z', close: 13 },
  ]
  assert.deepEqual(mergeExecutedCandles(history, live), [
    history[0], live[0], live[1],
  ])
})

test('live/history merge deduplicates equivalent instants with different ISO precision', () => {
  const history = [{ startedAt: '2026-12-18T00:00:00Z', close: 211.63 }]
  const live = [{ startedAt: '2026-12-18T00:00:00.000Z', close: 211.63 }]
  assert.deepEqual(mergeExecutedCandles(history, live), [live[0]])
})

test('range requests abort stale windows and ignore late responses', async () => {
  const pending = []
  const store = new ExecutedHistoryRequests((query, signal) => new Promise(resolve => {
    pending.push({ query, signal, resolve })
  }), () => {}, 0)

  store.set(request())
  await waitFor(() => pending.length === 1)
  store.set(request('2026-12-21T23:59:00.000Z'))
  await waitFor(() => pending.length === 2)
  assert.equal(pending[0].signal.aborted, true)

  pending[0].resolve(emptyRange)
  pending[1].resolve({
    startUtc: '2026-12-21T22:47:00.000Z',
    endUtc: '2026-12-21T23:59:00.000Z',
    candles: [],
    previousTradeBucketUtc: '2026-12-18T06:21:00.000Z',
  })
  await waitFor(() => !store.snapshot.loading)
  assert.equal(store.snapshot.page.endUtc, '2026-12-21T23:59:00.000Z')
  store.dispose()
})

test('cancellation aborts the active range and permits the same request to restart', async () => {
  const pending = []
  const store = new ExecutedHistoryRequests((query, signal) => new Promise(resolve => {
    pending.push({ query, signal, resolve })
  }), () => {}, 0)

  store.set(request())
  await waitFor(() => pending.length === 1)
  store.cancel()
  assert.equal(pending[0].signal.aborted, true)
  store.set(request())
  await waitFor(() => pending.length === 2)
  pending[1].resolve(emptyRange)
  await waitFor(() => !store.snapshot.loading)
  assert.equal(store.snapshot.page.endUtc, emptyRange.endUtc)
  store.dispose()
})
test('identical pending ranges are not fetched twice and failure can be retried', async () => {
  let calls = 0
  let shouldFail = true
  const valid = { ...emptyRange, previousTradeBucketUtc: null }
  const store = new ExecutedHistoryRequests(async () => {
    calls++
    if (shouldFail) throw new Error('offline')
    return valid
  }, () => {}, 0)

  store.set(request())
  store.set(request())
  await waitFor(() => store.snapshot.error !== null)
  assert.equal(calls, 1)
  assert.match(store.snapshot.error, /offline/)

  shouldFail = false
  store.retry()
  await waitFor(() => store.snapshot.page !== null)
  assert.equal(calls, 2)
  assert.equal(store.snapshot.page.previousTradeBucketUtc, null)
  store.dispose()
})
