import { useEffect } from 'react'

// Poll only visible pages; local data events and reconnect/focus refresh sooner.
export default function useReportRefresh(refresh) {
  useEffect(() => {
    let timer
    const run = () => { if (document.visibilityState !== 'hidden') refresh() }
    const changed = () => { clearTimeout(timer); timer = setTimeout(run, 300) }
    const events = ['focus', 'online', 'pms:reports-updated', 'pms:payments-updated', 'pms:stock-updated', 'pms:medicines-updated', 'pms:purchase-orders-updated', 'pms:branches-updated', 'pms:tenant-updated']
    const interval = setInterval(run, 30000)
    events.forEach(event => window.addEventListener(event, changed))
    document.addEventListener('visibilitychange', changed)
    return () => {
      clearInterval(interval)
      clearTimeout(timer)
      events.forEach(event => window.removeEventListener(event, changed))
      document.removeEventListener('visibilitychange', changed)
    }
  }, [refresh])
}
