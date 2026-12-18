import test from 'node:test'
import assert from 'node:assert/strict'
import { paymentConflict, attemptOutcome, generateQrCheckout, paymentFailureMessage } from './paymentAttemptRecovery.js'
import { preparePaymentQr } from './paymentQr.js'

test('reservation conflict recovers the actual attempt for the selected bill', () => {
  assert.deepEqual(paymentConflict({ data: { code: 'PAYMENT_RESERVATION_CONFLICT', billId: 9, paymentAttemptId: 15, attemptStatus: 'Pending' } }, '9'), { billId: '9', paymentAttemptId: 15, status: 'Pending' })
  assert.equal(paymentConflict({ data: { billId: 8, paymentAttemptId: 15 } }, 9), null)
  assert.equal(paymentConflict({ data: { message: 'Merchant not configured' } }, 9), null)
  assert.equal(paymentConflict({ data: { paymentAttemptId: -1 } }, 9), null)
})

test('unknown and legacy expired states cannot release a reservation', () => {
  for (const status of ['Pending', 'Processing', 'EXPIRED', 'ReconciliationRequired', undefined]) assert.equal(attemptOutcome(status), 'unresolved')
  assert.equal(attemptOutcome('Captured'), 'paid')
  for (const status of ['CANCELLED', 'TERMINATED', 'ExpiredConfirmed', 'FAILED']) assert.equal(attemptOutcome(status), 'released')
})

const payload = { billId: 9, amount: 2, idempotencyKey: 'new-intent' }
const pending = { billId: '9', paymentAttemptId: 8, status: 'Pending' }

test('Generate QR resumes the pending attempt without creating a second payment', async () => {
  let created = 0
  const response = await generateQrCheckout(payload, pending, {
    create: async () => { created++; throw new Error('Unexpected new payment') },
    reconcile: async id => assert.equal(id, 8),
    status: async () => ({ data: { billId: 9, amount: 2, status: 'Pending' } }),
    resume: async id => ({ data: { paymentAttemptId: id, amount: 2, paymentUrl: 'https://checkout.example/payment8' } }),
  })
  assert.equal(created, 0)
  assert.equal(response.data.paymentAttemptId, 8)
})

test('first reservation conflict automatically verifies and resumes its checkout', async () => {
  let created = 0
  const response = await generateQrCheckout(payload, null, {
    create: async () => { created++; throw Object.assign(new Error('Reserved'), { data: { billId: 9, paymentAttemptId: 8 } }) },
    reconcile: async () => {},
    status: async () => ({ data: { billId: 9, amount: 2, status: 'Pending' } }),
    resume: async () => ({ data: { paymentAttemptId: 8 } }),
  })
  assert.equal(created, 1)
  assert.equal(response.data.paymentAttemptId, 8)
})

test('paid attempts refresh the ledger instead of issuing another checkout', async () => {
  const response = await generateQrCheckout(payload, pending, {
    reconcile: async () => {},
    status: async () => ({ data: { billId: 9, status: 'Captured' } }),
  })
  assert.equal(response.data.status, 'Captured')
})

test('unverified, cross-bill or different-amount attempts never resume', async () => {
  for (const current of [{ billId: 10, amount: 2, status: 'Pending' }, { billId: 9, amount: 47.71, status: 'Pending' }, { billId: 9, amount: 2, status: 'ReconciliationRequired' }]) {
    await assert.rejects(generateQrCheckout(payload, pending, { reconcile: async () => {}, status: async () => ({ data: current }), resume: async () => assert.fail('Must not resume') }))
  }
})

test('checkout URLs render as local PNG QR images and provider data images are preserved', async () => {
  const qr = await preparePaymentQr({ paymentAttemptId: 8, amount: 2, paymentUrl: 'https://checkout.example/payment8' })
  assert.match(qr.qrImageUrl, /^data:image\/png;base64,iVBOR/)
  assert.equal(qr.checkoutType, 'hosted_link_qr')
  assert.equal((await preparePaymentQr(qr)).qrImageUrl, qr.qrImageUrl)
  await assert.rejects(preparePaymentQr({ qrId: 8 }))
  await assert.rejects(preparePaymentQr({ paymentUrl: 'javascript:alert(1)' }))
  await assert.rejects(preparePaymentQr({ paymentUrl: 'https://checkout.example', expiresAt: '2000-01-01T00:00:00Z' }))
})

test('failed Live verification never resumes a pending DB attempt or creates another charge', async () => {
  const error = Object.assign(new Error('Cashfree payment could not be verified.'), { status: 502, data: { traceId: 'trace-14' } })
  await assert.rejects(generateQrCheckout(payload, pending, {
    reconcile: async () => { throw error },
    status: async () => ({ data: { billId: 9, amount: 2, status: 'Pending' } }),
    resume: async () => assert.fail('Must not resume after unverified result'),
    create: async () => assert.fail('Must not create another charge'),
  }), error)
  const conflict = paymentConflict(error, 9)
  assert.equal(conflict.paymentAttemptId, 8)
  assert.match(conflict.failure, /result is unknown/)
  assert.match(conflict.failure, /trace-14/)
})

test('captured webhook result can recover a failed provider lookup without another checkout', async () => {
  const result = await generateQrCheckout(payload, pending, {
    reconcile: async () => { throw Object.assign(new Error('Provider timeout'), { status: 502 }) },
    status: async () => ({ data: { billId: 9, status: 'Captured' } }),
    resume: async () => assert.fail('No checkout needed'),
  })
  assert.equal(result.data.status, 'Captured')
  assert.match(paymentFailureMessage({ data: { code: 'GATEWAY_ENVIRONMENT_MISMATCH' } }), /original configuration/)
})
