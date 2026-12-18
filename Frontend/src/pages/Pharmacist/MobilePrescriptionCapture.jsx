import { useEffect, useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { uploadDraftPrescriptionPhoto } from '../../config/api'
import { captureRequest } from './mobileCaptureApi'
import './MobilePrescriptionCapture.css'

export default function MobilePrescriptionCapture() {
  const [params] = useSearchParams()
  const draftId = params.get('draftId')
  const validId = /^[1-9]\d*$/.test(draftId || '')
  const input = useRef(null)
  const sending = useRef(false)
  const [file, setFile] = useState(null)
  const preview = useRef(null)
  const [error, setError] = useState('')
  const [ready, setReady] = useState(false)
  const [busy, setBusy] = useState(false)
  const [sent, setSent] = useState(false)

  useEffect(() => {
    if (!file) return
    const url = URL.createObjectURL(file)
    if (preview.current) preview.current.src = url
    return () => URL.revokeObjectURL(url)
  }, [file])

  useEffect(() => {
    if (!validId) return
    const controller = new AbortController()
    captureRequest(`pharmacy/dispensing/drafts/${draftId}`, { signal: controller.signal })
      .then(() => setReady(true))
      .catch(e => { if (!controller.signal.aborted) setError(e.message) })
    return () => controller.abort()
  }, [draftId, validId])

  function selectFile(event) {
    const selected = event.target.files?.[0]
    event.target.value = ''
    if (!selected) return
    if (!['image/jpeg', 'image/png', 'image/webp'].includes(selected.type) || selected.size > 10 * 1024 * 1024) {
      setError('Choose a JPG, PNG or WebP photo up to 10 MB. Convert HEIC to JPG first.')
      return
    }
    setFile(selected); setError(''); setSent(false)
  }

  async function send() {
    if (!file || sending.current) return
    sending.current = true; setBusy(true); setError('')
    try {
      const body = new FormData()
      body.append('file', file)
      await uploadDraftPrescriptionPhoto(draftId, body)
      setSent(true); setFile(null)
    } catch (e) { setError(e.message || 'Upload failed. Please try again.') }
    finally { sending.current = false; setBusy(false) }
  }

  return <main className="mobile-rx-capture">
    <header><span>Pirnav Pharmacy</span><h1>Prescription camera</h1><p>Take a clear photo of the complete prescription and send it to your dispensing screen.</p></header>
    {!validId ? <p role="alert">Open the QR code from a saved prescription on your desktop.</p> : <>
      <p className="mobile-rx-draft">Prescription draft #{draftId}</p>
      {error ? <div role="alert"><p>{error}</p>{!ready ? <><Link to="/login" target="_blank" rel="noopener noreferrer">Sign in on this phone</Link><p>Use the same pharmacist account. Return here after signing in.</p><button onClick={() => window.location.reload()}>Check access again</button></> : null}</div> : null}
      {sent ? <section role="status"><h2>Photo sent</h2><p>Your desktop will display the photo automatically. For a new prescription, scan its new QR code.</p></section> : null}
      {file ? <img ref={preview} className="mobile-rx-preview" alt="Prescription photo to send" /> : null}
      <input ref={input} hidden type="file" accept="image/jpeg,image/png,image/webp" capture="environment" onChange={selectFile} />
      <button disabled={!ready || busy} onClick={() => input.current.click()}>{file ? 'Retake photo' : 'Open camera'}</button>
      {file ? <button className="mobile-rx-send" disabled={busy} onClick={send}>{busy ? 'Sending photo…' : 'Send to desktop'}</button> : null}
      <small>Allow camera access when asked. On iPhone or Android, your browser may offer a camera or photo picker. Keep this page open until the upload completes.</small>
    </>}
  </main>
}
