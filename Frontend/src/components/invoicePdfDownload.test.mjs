import test from 'node:test'
import assert from 'node:assert/strict'
import { fetchInvoicePdf } from './invoicePdfDownload.js'

test('accepts PDF bytes and sends fresh authenticated PDF request', async () => {
  const blob = await fetchInvoicePdf('/invoice', { Authorization: 'Bearer test' }, async (url, options) => {
    assert.equal(url, '/invoice')
    assert.equal(options.cache, 'no-store')
    assert.equal(options.headers.Accept, 'application/pdf')
    assert.equal(options.headers.Authorization, 'Bearer test')
    return new Response('%PDF-1.7\nexample', { headers: { 'Content-Type': 'application/pdf' } })
  })
  assert.equal(await blob.slice(0, 5).text(), '%PDF-')
})

test('surfaces server PDF failures with HTTP status', async () => {
  await assert.rejects(fetchInvoicePdf('/invoice', {}, async () => new Response(JSON.stringify({ Message: 'Renderer unavailable' }), { status: 500, headers: { 'Content-Type': 'application/json' } })), /Renderer unavailable.*HTTP 500/)
  await assert.rejects(fetchInvoicePdf('/invoice', {}, async () => new Response('', { status: 401 })), /session expired.*HTTP 401/)
})

test('does not download an HTML error, JSON body or invalid PDF as a bill', async () => {
  for (const [type, body] of [['text/html', '<html>offline</html>'], ['application/json', '{}'], ['application/pdf', ''], ['application/pdf', 'not a PDF']]) {
    await assert.rejects(fetchInvoicePdf('/invoice', {}, async () => new Response(body, { headers: { 'Content-Type': type } })))
  }
})
