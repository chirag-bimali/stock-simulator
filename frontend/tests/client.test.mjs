import test from 'node:test'
import assert from 'node:assert/strict'
import { ApiError, request } from '../src/shared/api/client.ts'

// No browser storage or real account is needed for an anonymous request.
Object.defineProperty(globalThis, 'localStorage', {value: {getItem: () => null}, configurable: true})

for (const status of [401, 503]) {
  test(`plain text error preserves HTTP ${status}`, async t => {
    t.mock.method(globalThis, 'fetch', async () => new Response('Not JSON', {status}))
    await assert.rejects(request('/auth/me'), error => error instanceof ApiError && error.status === status)
  })
}
