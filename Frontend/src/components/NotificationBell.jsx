import { useEffect, useRef, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { notificationApis, normalizeRole } from '../config/api'
import { setNotificationCount, useNotificationCount } from '../services/notificationManager'
import { notificationBody, notificationList, normalizeNotification } from './notificationModel'
import './NotificationBell.css'

export default function NotificationBell({ role, path, className = 'branch-admin-notification', iconClassName = 'branch-admin-icon' }) {
  const navigate = useNavigate()
  const count = useNotificationCount(role)
  const normalizedRole = normalizeRole(role)
  const supportsDropdown = normalizedRole === 'pharmacyAdmin'
  const [open, setOpen] = useState(false)
  const [recent, setRecent] = useState([])
  const [loadingRecent, setLoadingRecent] = useState(false)
  const [recentError, setRecentError] = useState('')
  const [busyId, setBusyId] = useState('')
  const wrapperRef = useRef(null)

  useEffect(() => {
    if (!supportsDropdown || !open) return undefined
    const controller = new AbortController()
    let active = true

    notificationApis.pharmacyAdmin
      .list({ folder: 'inbox', page: 1, pageSize: 5 }, { signal: controller.signal })
      .then((res) => {
        if (!active || controller.signal.aborted) return
        const body = notificationBody(res)
        const list = notificationList(res).map((item) => normalizeNotification(item, 'inbox'))
        const seen = new Set()
        const deduped = list.filter((entry) => {
          if (!entry.id) return true
          if (seen.has(entry.id)) return false
          seen.add(entry.id)
          return true
        })
        setRecent(deduped.slice(0, 5))
        const unread = body?.counts?.unread ?? body?.unreadCount ?? res?.unreadCount
        if (unread != null && Number.isFinite(Number(unread))) {
          setNotificationCount('pharmacyAdmin', Number(unread))
        }
      })
      .catch((err) => {
        if (!active || controller.signal.aborted || err?.name === 'AbortError' || err?.name === 'CanceledError') return
        setRecentError(err?.message || 'Unable to load recent notifications.')
      })
      .finally(() => {
        if (active && !controller.signal.aborted) setLoadingRecent(false)
      })

    return () => {
      active = false
      controller.abort()
    }
  }, [supportsDropdown, open])

  useEffect(() => {
    if (!open) return undefined
    function handleOutside(event) {
      if (wrapperRef.current && !wrapperRef.current.contains(event.target)) {
        setOpen(false)
      }
    }
    function handleEscape(event) {
      if (event.key === 'Escape') setOpen(false)
    }
    document.addEventListener('mousedown', handleOutside)
    document.addEventListener('keydown', handleEscape)
    return () => {
      document.removeEventListener('mousedown', handleOutside)
      document.removeEventListener('keydown', handleEscape)
    }
  }, [open])

  async function handleMarkRead(id) {
    if (!id || busyId) return
    setBusyId(id)
    try {
      await notificationApis.pharmacyAdmin.markRead(id)
      setRecent((prev) => prev.map((n) => (n.id === id ? { ...n, status: 'read' } : n)))
      const nextCount = Math.max(0, count - 1)
      setNotificationCount('pharmacyAdmin', nextCount)
      window.dispatchEvent(new CustomEvent('pms:notifications-updated', { detail: { role: 'pharmacyAdmin', unreadCount: nextCount } }))
    } catch {
      // Keep existing state if request fails
    } finally {
      setBusyId('')
    }
  }

  function goToNotifications(tab = '') {
    setOpen(false)
    navigate(tab ? `${path}?tab=${encodeURIComponent(tab)}` : path)
  }

  if (!supportsDropdown) {
    return (
      <button
        className={`${className} notification-bell`}
        type="button"
        aria-label="Notifications"
        title="Notifications"
        onClick={() => navigate(path)}
      >
        <svg className={iconClassName} viewBox="0 0 24 24" fill="none" aria-hidden="true">
          <path d="M6 9a6 6 0 0 1 12 0c0 7 2 7 2 9H4c0-2 2-2 2-9M10 21h4" />
        </svg>
        {count > 0 ? <b className="notification-bell-count">{count > 99 ? '99+' : count}</b> : null}
      </button>
    )
  }

  return (
    <div className="notification-bell-wrap" ref={wrapperRef}>
      <button
        className={`${className} notification-bell`}
        type="button"
        aria-label="Notifications"
        aria-expanded={open}
        aria-haspopup="menu"
        title="Notifications"
        onClick={() => {
          setOpen((prev) => {
            const next = !prev
            if (next) {
              setLoadingRecent(true)
              setRecentError('')
            }
            return next
          })
        }}
      >
        <svg className={iconClassName} viewBox="0 0 24 24" fill="none" aria-hidden="true">
          <path d="M6 9a6 6 0 0 1 12 0c0 7 2 7 2 9H4c0-2 2-2 2-9M10 21h4" />
        </svg>
        {count > 0 ? <b className="notification-bell-count">{count > 99 ? '99+' : count}</b> : null}
      </button>

      {open ? (
        <div className="notification-bell-dropdown" role="menu" aria-label="Recent notifications">
          <div className="notification-bell-dropdown-head">
            <div>
              <strong>Notifications</strong>
              <span>{count} unread</span>
            </div>
            <button type="button" className="notification-bell-view-all" onClick={() => goToNotifications()}>
              View All
            </button>
          </div>

          <div className="notification-bell-quick-filters">
            <button type="button" onClick={() => goToNotifications('stock')}>Stock Alerts</button>
            <button type="button" onClick={() => goToNotifications('expiry')}>Expiry Alerts</button>
            <button type="button" onClick={() => goToNotifications('purchase-orders')}>Orders</button>
            <button type="button" onClick={() => goToNotifications('stock-transfers')}>Transfers</button>
          </div>

          <div className="notification-bell-dropdown-list">
            {loadingRecent && !recent.length ? (
              <p className="notification-bell-empty">Loading recent notifications...</p>
            ) : recentError ? (
              <p className="notification-bell-empty is-error">{recentError}</p>
            ) : !recent.length ? (
              <p className="notification-bell-empty">No recent inbox notifications.</p>
            ) : (
              recent.map((item) => (
                <div className={`notification-bell-item is-${item.status}`} key={item.id}>
                  <button type="button" className="notification-bell-item-body" onClick={() => goToNotifications()}>
                    <strong translate="no">{item.title}</strong>
                    <span translate="no">{item.message}</span>
                  </button>
                  {item.status === 'unread' && item.id ? (
                    <button
                      type="button"
                      className="notification-bell-mark-read"
                      disabled={busyId === item.id}
                      onClick={() => handleMarkRead(item.id)}
                    >
                      {busyId === item.id ? '...' : 'Mark read'}
                    </button>
                  ) : null}
                </div>
              ))
            )}
          </div>
        </div>
      ) : null}
    </div>
  )
}
