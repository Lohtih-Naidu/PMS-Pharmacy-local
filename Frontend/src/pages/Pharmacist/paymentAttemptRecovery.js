export function paymentConflict(error, billId) {
  const body = error?.data?.data || error?.data || {}
  const id = Number(body.paymentAttemptId)
  if (!Number.isSafeInteger(id) || id <= 0 || (body.billId != null && String(body.billId) !== String(billId))) return null
  return { billId: String(billId), paymentAttemptId: id, status: body.attemptStatus || body.status || 'Pending', ...(Number(error.status) >= 500 || body.code === 'GATEWAY_ENVIRONMENT_MISMATCH' ? { failure: paymentFailureMessage(error) } : {}) }
}

export function paymentFailureMessage(error) {
  const body = error?.data || {}
  const reference = typeof body.traceId === 'string' ? ` Reference: ${body.traceId}.` : ''
  if (body.code === 'GATEWAY_ENVIRONMENT_MISMATCH') return `This attempt belongs to a different Cashfree environment or merchant configuration. The administrator must reconcile it using its original configuration.${reference}`
  if (Number(error?.status) >= 500 || /Cashfree payment could not be verified/i.test(error?.message || '')) {
    return `The server could not verify this Cashfree payment. Its result is unknown; pending does not mean failed. Ask the administrator to check Live credentials, the attempt's original environment and server/provider logs before collecting again.${reference}`
  }
  return error?.message || 'Payment could not be verified. Check the existing attempt before collecting again.'
}

export async function verifyExistingAttempt(attempt, api, { allowMissing = false } = {}) {
  let verificationError
  try { await api.reconcile(attempt.paymentAttemptId) }
  catch (error) { verificationError = error }
  // A webhook may have captured payment even while a provider lookup failed.
  // A pending DB row alone must never authorize resume after failed verification.
  const response = await api.status(attempt.paymentAttemptId)
  const current = response?.data || response
  if (String(current.billId) !== String(attempt.billId)) throw new Error('Existing payment belongs to another bill.')
  if (verificationError && attemptOutcome(current.status) !== 'paid') {
    const missing = verificationError.status === 409 && /^Cashfree (order|link) is not available yet\.$/.test(verificationError.data?.message || '')
    if (!allowMissing || !missing) throw verificationError
  }
  return current
}

export function attemptOutcome(status) {
  const value = String(status || '').toLowerCase()
  if (['captured', 'paid', 'success', 'completed'].includes(value)) return 'paid'
  if (['cancelled', 'terminated', 'expiredconfirmed', 'failed'].includes(value)) return 'released'
  return 'unresolved'
}

export async function generateQrCheckout(payload, blockedAttempt, api) {
  let attempt = blockedAttempt?.billId === String(payload.billId) ? blockedAttempt : null
  if (!attempt) {
    try { return await api.create(payload) }
    catch (error) {
      attempt = paymentConflict(error, payload.billId)
      if (!attempt) throw error
    }
  }
  try {
    const current = await verifyExistingAttempt(attempt, api, { allowMissing: true })
    const outcome = attemptOutcome(current.status)
    if (outcome === 'paid') return { data: { ...current, status: 'Captured' } }
    if (outcome === 'released') return await api.create(payload)
    if (String(current.status).toLowerCase() !== 'pending') throw new Error('This payment requires administrator reconciliation before another QR can be issued.')
    if (Math.round(Number(current.amount) * 100) !== Math.round(Number(payload.amount) * 100)) {
      throw new Error('The existing checkout has a different amount. Resolve that checkout before requesting a different amount.')
    }
    return await api.resume(attempt.paymentAttemptId)
  } catch (error) {
    error.data = { ...error.data, billId: payload.billId, paymentAttemptId: attempt.paymentAttemptId, attemptStatus: attempt.status }
    throw error
  }
}
