import { apiUrl, authTokenFor } from '../../config/api.js'

export async function captureRequest(path, { signal, blob = false } = {}) {
  const token = authTokenFor(path, 'pharmacist')
  if (!token) throw new Error('Sign in as the same pharmacist on this phone, then return to this page.')
  const response = await fetch(apiUrl(path), {
    signal, cache: 'no-store',
    headers: { Authorization: `Bearer ${token}`, 'ngrok-skip-browser-warning': 'true' },
  })
  if (!response.ok) {
    const body = await response.json().catch(() => ({}))
    throw new Error(body.message || (response.status === 401 ? 'Your session expired. Sign in again.' : 'Unable to access this prescription. Check the pharmacist account and draft status.'))
  }
  return blob ? response.blob() : response.json()
}

export function captureLink(draftId, origin = window.location.origin) {
  const url = new URL('/mobile/prescription-capture', origin)
  url.searchParams.set('draftId', String(draftId))
  return url.href
}
