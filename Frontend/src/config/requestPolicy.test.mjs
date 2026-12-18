import test from 'node:test'
import assert from 'node:assert/strict'
import { requestPolicy, readRequestSharing } from './requestPolicy.js'

test('read failures have bounded waits without automatic retry storms; writes retain their budget', () => {
  assert.equal(requestPolicy('pharmacy/dispensing/drafts/1').timeout, 15000)
  assert.equal(requestPolicy('pharmacy/reports/sales').timeout, 30000)
  assert.equal(requestPolicy('payments/manual', { method: 'POST' }).timeout, 60000)
  assert.equal(requestPolicy('pharmacy/pending').maxRetries, 0)
  assert.equal(requestPolicy('pharmacy/pending', { timeout: 45000, maxRetries: 1 }).timeout, 45000)
  assert.equal(requestPolicy('pharmacy/pending', { maxRetries: 1 }).maxRetries, 1)
})

test('sharing fresh in-flight GETs does not enable stale response caching or couple independent cancellation', () => {
  assert.deepEqual(readRequestSharing({ cache: 'no-store' }), { dedupe: true, cache: false })
  assert.equal(readRequestSharing({ signal: new AbortController().signal }).dedupe, false)
  assert.equal(readRequestSharing({ dedupe: false }).dedupe, false)
  assert.equal(readRequestSharing({ __retries: 1 }).dedupe, false)
})

test('identical simultaneous no-store reads use one fetch and the next read makes a fresh fetch', async () => {
  const { getPendingPharmacyPrescriptions, clearApiCaches } = await import('./api.js')
  const previousFetch = globalThis.fetch
  const previousLocal = globalThis.localStorage
  const previousSession = globalThis.sessionStorage
  globalThis.localStorage = globalThis.sessionStorage = { getItem: () => null, setItem() {}, removeItem() {} }
  let calls = 0
  let finish
  globalThis.fetch = async () => {
    calls++
    await new Promise(resolve => { finish = resolve })
    return new Response(JSON.stringify({ items: [{ id: calls }] }), { headers: { 'Content-Type': 'application/json' } })
  }
  try {
    clearApiCaches()
    const first = getPendingPharmacyPrescriptions({}, { cache: 'no-store' })
    const second = getPendingPharmacyPrescriptions({}, { cache: 'no-store' })
    assert.equal(calls, 1)
    finish()
    assert.deepEqual(await first, await second)
    const third = getPendingPharmacyPrescriptions({}, { cache: 'no-store' })
    assert.equal(calls, 2)
    finish()
    assert.equal((await third).items[0].id, 2)
  } finally {
    clearApiCaches()
    globalThis.fetch = previousFetch
    globalThis.localStorage = previousLocal
    globalThis.sessionStorage = previousSession
  }
})

test('a failing gateway read is not silently repeated by default', async () => {
  const { getPendingPharmacyPrescriptions } = await import('./api.js')
  const originalFetch = globalThis.fetch
  const previousLocal = globalThis.localStorage
  const previousSession = globalThis.sessionStorage
  globalThis.localStorage = globalThis.sessionStorage = { getItem: () => null, setItem() {}, removeItem() {} }
  let calls = 0
  globalThis.fetch = async () => { calls++; return new Response(JSON.stringify({ message: 'Offline' }), { status: 503, headers: { 'Content-Type': 'application/json' } }) }
  try {
    await assert.rejects(getPendingPharmacyPrescriptions({}, { cache: 'no-store' }), /Offline/)
    assert.equal(calls, 1)
  } finally { globalThis.fetch = originalFetch; globalThis.localStorage = previousLocal; globalThis.sessionStorage = previousSession }
})
