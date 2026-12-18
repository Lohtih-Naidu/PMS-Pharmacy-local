import { useEffect, useRef, useState } from 'react'
import { getPaymentGatewayAttemptStatus, reconcilePaymentGatewayAttempt, resumePaymentGatewayAttempt } from '../config/api'
import { attemptOutcome, paymentFailureMessage, verifyExistingAttempt } from '../pages/Pharmacist/paymentAttemptRecovery.js'
import { preparePaymentQr } from '../pages/Pharmacist/paymentQr.js'

export default function PaymentAttemptRecovery({ attempt, onResolved, onRefresh }) {
  const [busy, setBusy] = useState(false)
  const [status, setStatus] = useState(attempt.status)
  const [checkout, setCheckout] = useState(null)
  const [message, setMessage] = useState('An earlier Cashfree payment must be checked before collecting another payment.')
  const alive = useRef(true)
  useEffect(() => { alive.current = true; return () => { alive.current = false } }, [])
  async function check(resume = false) {
    if (busy) return
    setBusy(true)
    try {
      const current = await verifyExistingAttempt(attempt, {
        reconcile: reconcilePaymentGatewayAttempt,
        status: getPaymentGatewayAttemptStatus,
      }, { allowMissing: resume })
      if (!alive.current) return
      if (String(current.billId) !== attempt.billId) throw new Error('Payment attempt does not match this bill.')
      setStatus(current.status)
      const outcome = attemptOutcome(current.status)
      if (outcome !== 'unresolved') {
        await onResolved(outcome)
        return
      }
      if (resume && String(current.status).toLowerCase() === 'pending') {
        const response = await resumePaymentGatewayAttempt(attempt.paymentAttemptId)
        if (!alive.current) return
        const data = response?.data || response
        if (Number(data.paymentAttemptId) !== attempt.paymentAttemptId) throw new Error('Unexpected payment attempt returned.')
        if (attemptOutcome(data.status) === 'paid') { await onResolved('paid'); return }
        if (!data.qrImageUrl && !/^https:\/\//i.test(data.paymentUrl || '')) throw new Error('Existing checkout is unavailable. Check payment status again or contact the administrator.')
        const checkout = await preparePaymentQr(data)
        if (!alive.current) return
        setCheckout(checkout)
      }
      setMessage('This payment is still unresolved. Use its existing checkout, then check payment status. Do not collect the amount again.')
      await onRefresh()
    } catch (error) {
      if (alive.current) { setCheckout(null); setMessage(paymentFailureMessage(error)) }
    } finally { if (alive.current) setBusy(false) }
  }
  return <section className="pm-alert is-info" role="status" style={{ display: 'block', margin: '16px 0' }}>
    <strong>Existing Cashfree attempt #{attempt.paymentAttemptId} · {status}</strong>
    <p>{message}</p>
    {attempt.failure && <p role="alert"><strong>Last verification error:</strong> {attempt.failure}</p>}
    <p>Give the administrator bill #{attempt.billId} and attempt #{attempt.paymentAttemptId}. A new payment will not be created while verification is unresolved.</p>
    {checkout && <div>
      <p>Existing checkout amount: {new Intl.NumberFormat('en-IN', { style: 'currency', currency: 'INR' }).format(checkout.amount)}</p>
      {checkout.qrImageUrl && <img src={checkout.qrImageUrl} alt="Existing Cashfree payment QR" style={{ maxWidth: '240px' }} />}
      {checkout.checkoutType === 'hosted_link_qr' && <p>Scan to open Cashfree checkout and complete payment there.</p>}
      {/^https:\/\//i.test(checkout.paymentUrl || '') && <p><a href={checkout.paymentUrl} target="_blank" rel="noopener noreferrer">Open existing Cashfree checkout</a></p>}
    </div>}
    <div className="pm-actions">
      <button type="button" className="pm-button" disabled={busy} onClick={() => check()}>{busy ? 'Checking...' : 'Check existing payment'}</button>
      <button type="button" className="pm-button" disabled={busy} onClick={() => check(true)}>Resume existing checkout</button>
    </div>
  </section>
}
