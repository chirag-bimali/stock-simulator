import test from 'node:test'
import assert from 'node:assert/strict'
import { createFeed } from '../src/features/investor/market/feed.ts'

const tick = () => new Promise(resolve => setImmediate(resolve))
test('polls coalesce; mutation invalidation discards in-flight values and fetches again', async () => {
  const pending = [], seen = []
  const feed = createFeed(() => new Promise(resolve => pending.push(resolve)), state => seen.push(state))
  feed.poll(); feed.poll(); feed.refresh(); feed.refresh()
  await tick(); assert.equal(pending.length, 1)
  pending.shift()('before mutation'); await tick()
  assert.equal(pending.length, 1); assert.ok(!seen.some(s => s.data === 'before mutation'))
  pending.shift()('fresh'); await tick(); assert.equal(seen.at(-1).data, 'fresh')
  feed.poll(); feed.stop(); await tick(); pending.shift()('late'); await tick(); assert.equal(seen.at(-1).data, 'fresh')
})

test('a failed refresh preserves data and marks it stale', async () => {
  let fail = false, last
  const feed = createFeed(async () => {if (fail) throw Error('offline'); return 42}, state => {last = state})
  feed.poll(); await tick(); fail = true; feed.poll(); await tick()
  assert.equal(last.data, 42); assert.equal(last.stale, true); assert.match(last.error, /offline/)
})
