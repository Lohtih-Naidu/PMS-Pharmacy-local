export function requestPolicy(path, options = {}) {
  const method = String(options.method || 'GET').toUpperCase()
  const read = method === 'GET' || method === 'HEAD'
  const longRead = /(?:reports|export|invoice-pdf)/i.test(path)
  const timeout = options.timeout ?? (read ? (longRead ? 30000 : 15000) : 60000)
  return { timeout, maxRetries: options.maxRetries ?? 0, read }
}

// No-store reads may share only an actively running identical request. They
// never read a completed cached response, so failures cannot serve stale data.
export function readRequestSharing(options = {}) {
  return {
    dedupe: !options.signal && options.dedupe !== false && !options.validateResponse && !options.__retriedTenant && !options.__retriedAuth && !options.__retries,
    cache: options.cache !== 'no-store' && options.cache !== 'reload',
  }
}
