export async function fetchInvoicePdf(url, headers, fetchImpl = fetch) {
  const controller = new AbortController()
  const timer = setTimeout(() => controller.abort(), 30000)
  try {
    const response = await fetchImpl(url, { headers: { ...headers, Accept: 'application/pdf' }, cache: 'no-store', signal: controller.signal })
    const type = (response.headers.get('content-type') || '').toLowerCase()
    if (!response.ok) {
      let message = ''
      if (type.includes('json')) {
        const body = await response.json().catch(() => ({}))
        message = body.message || body.Message || body.detail || body.title || ''
      }
      const fallback = { 401: 'Your session expired. Sign in again to download this bill.', 403: 'You do not have permission to download this bill.', 404: 'The bill PDF endpoint or bill was not found. Ask the backend developer to check the invoice route.', 409: 'The bill PDF is not ready. Refresh the bill and retry.', 500: 'The server failed to generate the bill PDF. Ask the backend developer to check PDF generation logs.', 502: 'The invoice server is unavailable.', 503: 'The invoice service is temporarily unavailable.' }
      throw new Error(`${message || fallback[response.status] || 'Could not download the bill PDF.'} (HTTP ${response.status})`)
    }
    if (!type.includes('application/pdf')) throw new Error('The server returned a non-PDF response. The invoice endpoint must return PDF bytes, not JSON or an HTML page.')
    const blob = await response.blob()
    if (await blob.slice(0, 5).text() !== '%PDF-') throw new Error('The server returned an empty or invalid PDF. Ask the backend developer to check invoice generation.')
    return blob
  } catch (error) {
    if (controller.signal.aborted) throw new Error('Bill PDF download timed out. Please retry or ask the backend developer to check the invoice service.', { cause: error })
    if (error instanceof TypeError) throw new Error('Could not reach the invoice server. Check the server connection and PDF endpoint CORS configuration.', { cause: error })
    throw error
  } finally { clearTimeout(timer) }
}
