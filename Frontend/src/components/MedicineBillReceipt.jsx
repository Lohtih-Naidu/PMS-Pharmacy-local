import { useEffect, useState } from 'react'
import { getBill, downloadBillInvoicePdf } from '../config/api'
import { DEFAULT_BILL_TEMPLATE } from './medicineBillTemplate'
import './MedicineBillReceipt.css'

const shown = value => value === undefined || value === null || value === '' ? '—' : String(value)
export default function MedicineBillReceipt({ billId, status }) {
  const [result, setResult] = useState({})
  const [retry, setRetry] = useState(0)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  useEffect(() => {
    let active = true
    getBill(billId).then(response => {
      if (!active) return
      const bill = response?.bill || response?.Bill || response?.data || response
      setResult({ billId, bill })
      setError('')
    }).catch(e => { if (active) setError(e.message || 'Unable to load medicine bill.') })
    return () => { active = false }
  }, [billId, retry])
  const bill = result.billId === billId ? result.bill : null
  if (!bill) return <div role="status">{error || 'Loading medicine bill…'} {error && <button type="button" onClick={() => setRetry(v => v + 1)}>Retry bill</button>}</div>
  const invoice = bill.invoice || bill
  const config = { ...DEFAULT_BILL_TEMPLATE, ...invoice.billTemplate }
  const seller = invoice.seller || {}
  const patient = invoice.patient || {}
  const money = value => value == null ? '—' : new Intl.NumberFormat('en-IN', { style: 'currency', currency: status.currency || 'INR' }).format(value)
  const items = invoice.items || []
  async function download(openForPrint = false) {
    setError('')
    setBusy(true)
    try { await downloadBillInvoicePdf(billId, { openForPrint }) } catch (e) { setError(e.message || 'Could not download bill.') } finally { setBusy(false) }
  }
  return <article className={`medicine-receipt ${config.template === 'compact' ? 'is-compact' : ''}`} aria-label="Paid medicine bill">
    <header>{/^https:\/\//i.test(config.logoUrl) && <img src={config.logoUrl} alt="Pharmacy logo" referrerPolicy="no-referrer" />}<h2>{config.title}</h2><strong>{shown(seller.name)}</strong><p>{shown(seller.branchName)} · {shown(seller.address)}</p><p>Phone: {shown(seller.phone)} · Email: {shown(seller.email)}</p><p>GSTIN: {shown(seller.gstin)} · Drug licence: {shown(seller.licenseNumber)}</p></header>
    <p><strong>Bill ID: {shown(invoice.billId || bill.id || billId)}</strong> · Invoice: {shown(invoice.invoiceNumber)} · Date: {shown(invoice.issuedAt || bill.billDate)}</p>
    <p>Patient: {shown(patient.name)} · Patient ID: {shown(patient.id || bill.patientId)} · Prescription: {shown(invoice.prescriptionId)}</p>
    {config.showGender && <p>Age: {shown(patient.age)} · Gender: {shown(patient.gender)}</p>}
    {config.showPatientContact && <p>Phone: {shown(patient.phone)} · Address: {shown(patient.address)}</p>}
    <p>Prescriber: {shown(invoice.prescriberName)} · Pharmacist: {shown(invoice.pharmacistName)}</p>
    <div className="medicine-receipt-scroll"><table><thead><tr><th>Medicine</th>{config.showBatch && <><th>Batch / Expiry</th><th>HSN</th></>}<th>Qty / Unit</th><th>Rate</th><th>Discount</th>{config.showGst && <th>GST %</th>}<th>Amount</th></tr></thead><tbody>{items.map((item, index) => <tr key={item.id || index}><td>{shown(item.medicineName)}<small>{item.strength} {item.dosageForm}</small></td>{config.showBatch && <><td>{shown(item.batchNumber)} / {shown(item.expiryDate)}</td><td>{shown(item.hsnCode)}</td></>}<td>{shown(item.quantity)} {item.unit}</td><td>{money(item.rate)}</td><td>{money(item.discount)}</td>{config.showGst && <td>{shown(item.gst)}</td>}<td>{money(item.total)}</td></tr>)}</tbody></table></div>
    {!items.length && <p>Medicine details are unavailable. Retry or download the backend PDF.</p>}
    <dl>{Object.entries({ Subtotal: invoice.subTotal, Discount: invoice.discount, ...(config.showGst ? { CGST: invoice.cgstAmount, SGST: invoice.sgstAmount, IGST: invoice.igstAmount, 'Total GST': invoice.gstAmount } : {}), 'Round off': invoice.roundOff, 'Grand total': status.grandTotal, Paid: status.paidAmount, Balance: status.balanceDue }).map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{money(value)}</dd></div>)}</dl>
    <p>Payment: {shown(status.status)} · {(invoice.payments || []).map(p => `${shown(p.paymentMode)} (${shown(p.transactionId)})`).join(', ') || 'See payment history below'}</p>
    <p>{config.terms}</p><footer>{config.footer}</footer>
    {!bill.invoice && <p>Receipt uses available backend bill records. Extended identity, tax and template snapshots require the backend update; missing fields appear as —.</p>}
    {error && <p role="alert">{error}</p>}
    <button type="button" onClick={() => download()} disabled={busy}>{busy ? 'Downloading…' : 'Download bill PDF'}</button>
    <button type="button" onClick={() => download(true)} disabled={busy}>Open PDF to print</button>
  </article>
}
