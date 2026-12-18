import assert from 'node:assert/strict'
import { test } from 'node:test'
import { captureLink, captureRequest } from './mobileCaptureApi.js'

test('phone links bind only the draft ID and contain no authentication secrets', () => {
  const link = new URL(captureLink(42, 'https://pharmacy.example'))
  assert.equal(link.pathname, '/mobile/prescription-capture')
  assert.deepEqual([...link.searchParams], [['draftId', '42']])
})

test('capture reads require pharmacist authentication before contacting the server', async () => {
  const originalSession = globalThis.sessionStorage
  const originalLocal = globalThis.localStorage
  const originalFetch = globalThis.fetch
  globalThis.sessionStorage = { getItem: () => null }
  globalThis.localStorage = { getItem: () => null }
  let requested = false
  globalThis.fetch = async () => { requested = true; throw new Error('Unexpected request') }
  try {
    await assert.rejects(captureRequest('pharmacy/dispensing/drafts/42'), /Sign in as the same pharmacist/)
    assert.equal(requested, false)
  } finally {
    globalThis.sessionStorage = originalSession
    globalThis.localStorage = originalLocal
    globalThis.fetch = originalFetch
  }
})
