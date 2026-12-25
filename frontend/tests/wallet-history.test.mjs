import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { walletHistoryView } from '../src/features/investor/pages/walletHistoryView.ts'

const walletPage = readFileSync(new URL('../src/features/investor/pages/WalletPage.tsx', import.meta.url), 'utf8')

test('failed payment-attempt history stays visible and retries history only', () => {
  assert.match(walletPage, /Payment attempts couldn’t be loaded/)
  assert.match(walletPage, /Retry history/)
  assert.match(walletPage, /onClick=\{\(\) => paymentAttempts\.reload\(\)\}/)
})

test('empty wallet history requires a successful payment-attempt load', () => {
  assert.match(walletPage, /walletHistoryView\(\s*history\.length > 0,\s*paymentAttempts\.data !== null,\s*paymentAttempts\.loading,\s*paymentAttempts\.error,/)
})

test('attempt-load failure never becomes an empty history and preserves existing rows', () => {
  assert.equal(walletHistoryView(false, false, false, '503'), 'attempts-unavailable')
  assert.equal(walletHistoryView(true, false, false, '503'), 'rows-unavailable')
  assert.equal(walletHistoryView(false, true, false, ''), 'empty')
  assert.equal(walletHistoryView(false, false, true, ''), 'loading')
})
