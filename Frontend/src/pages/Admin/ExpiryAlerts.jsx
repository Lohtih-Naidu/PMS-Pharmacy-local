import { confirmAction } from '../../components/confirmAction'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { useToast } from '../../components/ToastProvider'
import RowActions from '../../components/RowActions'
import { formatDaysRemainingLabel } from '../../components/expiryAlertModel'
import {
  disposeInventoryBatch,
  listPharmacyBranches,
  quarantineInventoryBatch,
} from '../../config/api'
import {
  fetchExpiryAlertsSnapshot,
  summarizeExpiryAlerts,
  unwrapExpiryArray as unwrapArray,
} from './expiryAlertsUtils'
import AdminLayout from './AdminLayout'
import './ExpiryAlerts.css'

function formatMoney(value) {
  if (value === null || value === undefined || value === '' || !Number.isFinite(Number(value))) return '—'
  return `₹${Number(value).toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`
}

function normalizeStatusParam(raw) {
  const s = String(raw || '').trim().toLowerCase()
  if (s === 'expired') return 'expired'
  if (s === 'expiring-today' || s === 'today') return 'expiring-today'
  if (s === 'within-7' || s === '7') return 'within-7'
  if (s === 'within-30' || s === '30' || s === 'near' || s === 'near-expiry' || s === 'expiring-soon') return 'expiring-soon'
  return 'all'
}

export default function ExpiryAlerts() {
  const navigate = useNavigate()
  const location = useLocation()
  const { showToast } = useToast()

  const initialParams = useMemo(() => new URLSearchParams(location.search || ''), [location.search])

  const [expiryHorizonDays, setExpiryHorizonDays] = useState(30)
  const [alerts, setAlerts] = useState([])
  const [branches, setBranches] = useState([])
  const [loading, setLoading] = useState(true)
  const [loadError, setLoadError] = useState('')
  const [viewingItem, setViewingItem] = useState(null)

  const [filterState, setFilterState] = useState(() => ({
    searchKey: location.search || '',
    statusFilter: normalizeStatusParam(initialParams.get('status')),
    pharmacyFilter: initialParams.get('pharmacy') || 'all',
    branchFilter: initialParams.get('branch') || 'all',
    medicineFilter: initialParams.get('medicine') || initialParams.get('search') || '',
    batchFilter: initialParams.get('batch') || '',
    fromDate: '',
    toDate: '',
  }))

  const activeFilters = useMemo(() => {
    const searchKey = location.search || ''
    if (filterState.searchKey === searchKey) return filterState
    const p = new URLSearchParams(searchKey)
    return {
      searchKey,
      statusFilter: p.has('status') ? normalizeStatusParam(p.get('status')) : filterState.statusFilter,
      pharmacyFilter: p.has('pharmacy') ? (p.get('pharmacy') || 'all') : filterState.pharmacyFilter,
      branchFilter: p.has('branch') ? (p.get('branch') || 'all') : filterState.branchFilter,
      medicineFilter: (p.has('medicine') || p.has('search')) ? (p.get('medicine') || p.get('search') || '') : filterState.medicineFilter,
      batchFilter: p.has('batch') ? (p.get('batch') || '') : filterState.batchFilter,
      fromDate: filterState.fromDate,
      toDate: filterState.toDate,
    }
  }, [filterState, location.search])

  const { statusFilter, pharmacyFilter, branchFilter, medicineFilter, batchFilter, fromDate, toDate } = activeFilters
  const updateFilter = (patch) => setFilterState((prev) => ({
    ...(prev.searchKey === (location.search || '') ? prev : activeFilters),
    searchKey: location.search || '',
    ...patch,
  }))
  const setStatusFilter = (val) => updateFilter({ statusFilter: val })
  const setPharmacyFilter = (val) => updateFilter({ pharmacyFilter: val })
  const setBranchFilter = (val) => updateFilter({ branchFilter: val })
  const setMedicineFilter = (val) => updateFilter({ medicineFilter: val })
  const setBatchFilter = (val) => updateFilter({ batchFilter: val })
  const setFromDate = (val) => updateFilter({ fromDate: val })
  const setToDate = (val) => updateFilter({ toDate: val })

  const abortRef = useRef(null)

  const loadAlerts = useCallback(async () => {
    abortRef.current?.abort()
    const controller = new AbortController()
    abortRef.current = controller
    const signal = controller.signal

    setLoading(true)
    setLoadError('')
    try {
      const [snapshot, branchesRes] = await Promise.all([
        fetchExpiryAlertsSnapshot({ signal }),
        listPharmacyBranches().catch(() => null),
      ])

      if (signal.aborted || !snapshot) return

      setExpiryHorizonDays(snapshot.expiryHorizonDays)
      setBranches(branchesRes ? unwrapArray(branchesRes) : [])
      setAlerts(snapshot.alerts)
    } catch (error) {
      if (signal.aborted || error?.name === 'AbortError' || error?.name === 'CanceledError') return
      setLoadError(error?.message || 'Unable to load expiry alerts.')
    } finally {
      if (!signal.aborted) setLoading(false)
    }
  }, [])

  useEffect(() => {
    let mounted = true
    Promise.resolve().then(() => {
      if (mounted) loadAlerts()
    })
    const onSync = () => loadAlerts()
    const onStorage = (e) => {
      if (e?.key && !['pms:inventory-sync-ts', 'workingPharmacyId', 'workingBranchId'].includes(e.key)) return
      loadAlerts()
    }
    const onVisibility = () => {
      if (typeof document !== 'undefined' && document.visibilityState === 'visible') {
        loadAlerts()
      }
    }
    window.addEventListener('pms:medicines-updated', onSync)
    window.addEventListener('pms:stock-updated', onSync)
    window.addEventListener('pms:notifications-updated', onSync)
    window.addEventListener('pms:settings-updated', onSync)
    window.addEventListener('pms:pharmacy-settings-updated', onSync)
    window.addEventListener('pms:branches-updated', onSync)
    window.addEventListener('pms:tenant-updated', onSync)
    window.addEventListener('storage', onStorage)
    document.addEventListener('visibilitychange', onVisibility)
    return () => {
      mounted = false
      abortRef.current?.abort()
      window.removeEventListener('pms:medicines-updated', onSync)
      window.removeEventListener('pms:stock-updated', onSync)
      window.removeEventListener('pms:notifications-updated', onSync)
      window.removeEventListener('pms:settings-updated', onSync)
      window.removeEventListener('pms:pharmacy-settings-updated', onSync)
      window.removeEventListener('pms:branches-updated', onSync)
      window.removeEventListener('pms:tenant-updated', onSync)
      window.removeEventListener('storage', onStorage)
      document.removeEventListener('visibilitychange', onVisibility)
    }
  }, [loadAlerts])

  async function handleQuarantineToggle(item) {
    if (!item?.batchId) {
      showToast('Batch ID is required by the backend to quarantine this batch.', 'error')
      return
    }
    const nextState = !item.isQuarantined
    const actionLabel = nextState ? 'quarantine' : 'release from quarantine'
    if (!await confirmAction(`Are you sure you want to ${actionLabel} batch ${item.batchNumber} (${item.medicineName})?`)) return
    try {
      await quarantineInventoryBatch(item.batchId, { isActive: nextState })
      showToast(`Batch ${item.batchNumber} ${nextState ? 'quarantined' : 'released'}.`, 'success')
      window.dispatchEvent(new CustomEvent('pms:stock-updated'))
      window.dispatchEvent(new CustomEvent('pms:notifications-updated', { detail: { role: 'pharmacyAdmin' } }))
      loadAlerts()
    } catch (err) {
      showToast(err?.message || 'Failed to update quarantine status.', 'error')
    }
  }

  async function handleDispose(item) {
    if (!item?.batchId) {
      showToast('Batch ID is required by the backend to dispose this batch.', 'error')
      return
    }
    if (!await confirmAction(`Dispose expired batch ${item.batchNumber} of ${item.medicineName} (${item.availableQuantity} units)?`)) return
    try {
      await disposeInventoryBatch(item.batchId, { reason: 'Expired batch disposal from Expiry Alerts' })
      showToast(`Batch ${item.batchNumber} disposed.`, 'success')
      window.dispatchEvent(new CustomEvent('pms:stock-updated'))
      window.dispatchEvent(new CustomEvent('pms:notifications-updated', { detail: { role: 'pharmacyAdmin' } }))
      loadAlerts()
    } catch (err) {
      showToast(err?.message || 'Failed to dispose batch.', 'error')
    }
  }

  function handleAdjustInStock(item) {
    const queryVal = item.batchNumber !== '—' ? item.batchNumber : item.medicineName
    const view = item.statusCode === 'expired' ? 'expired' : 'near'
    navigate(`/admin/stock?view=${view}&search=${encodeURIComponent(queryVal)}`)
  }

  const pharmacyOptions = useMemo(() => {
    const set = new Set(alerts.map((a) => a.pharmacyName).filter(Boolean))
    return Array.from(set).sort()
  }, [alerts])

  const branchOptions = useMemo(() => {
    const set = new Set([
      ...alerts.map((a) => a.branchName).filter(Boolean),
      ...branches.map((b) => b?.name || b?.branchName || b?.BranchName).filter(Boolean),
    ])
    return Array.from(set).sort()
  }, [alerts, branches])

  const counts = useMemo(
    () => summarizeExpiryAlerts(alerts, expiryHorizonDays),
    [alerts, expiryHorizonDays]
  )

  const filteredItems = useMemo(() => {
    const medQ = medicineFilter.trim().toLowerCase()
    const batchQ = batchFilter.trim().toLowerCase()
    return alerts.filter((item) => {
      if (pharmacyFilter !== 'all' && item.pharmacyName !== pharmacyFilter) return false
      if (branchFilter !== 'all' && item.branchName !== branchFilter) return false
      if (medQ && !`${item.medicineName} ${item.medicineCode}`.toLowerCase().includes(medQ)) return false
      if (batchQ && !String(item.batchNumber || '').toLowerCase().includes(batchQ)) return false
      if (fromDate && item.expiryDate !== '—' && item.expiryDate < fromDate) return false
      if (toDate && item.expiryDate !== '—' && item.expiryDate > toDate) return false

      if (statusFilter === 'expired') return item.daysLeft !== null && item.daysLeft < 0
      if (statusFilter === 'expiring-today') return item.daysLeft === 0
      if (statusFilter === 'within-7') return item.daysLeft !== null && item.daysLeft >= 0 && item.daysLeft <= 7
      if (statusFilter === 'expiring-soon') return item.daysLeft !== null && item.daysLeft >= 0 && item.daysLeft <= expiryHorizonDays
      return true
    })
  }, [alerts, pharmacyFilter, branchFilter, medicineFilter, batchFilter, fromDate, toDate, statusFilter, expiryHorizonDays])

  function clearFilters() {
    setFilterState({
      searchKey: location.search || '',
      statusFilter: 'all',
      pharmacyFilter: 'all',
      branchFilter: 'all',
      medicineFilter: '',
      batchFilter: '',
      fromDate: '',
      toDate: '',
    })
  }

  const summaryCards = [
    {
      key: 'all',
      label: 'Total Expiry Alerts',
      value: counts.total,
      sub: 'All active alert batches',
      accent: '#0f766e',
      bg: '#ccfbf1',
    },
    {
      key: 'expired',
      label: 'Expired Batches',
      value: counts.expired,
      sub: 'Critical — halt dispensing',
      accent: '#dc2626',
      bg: '#fee2e2',
    },
    {
      key: 'expiring-today',
      label: 'Expiring Today',
      value: counts.today,
      sub: 'Expires today',
      accent: '#ea580c',
      bg: '#ffedd5',
    },
    {
      key: 'within-7',
      label: 'Expiring Within 7 Days',
      value: counts.within7,
      sub: 'Immediate FEFO priority',
      accent: '#d97706',
      bg: '#fef3c7',
    },
    {
      key: 'expiring-soon',
      label: `Expiring Within ${expiryHorizonDays} Days`,
      value: counts.withinHorizon,
      sub: `Horizon: ${expiryHorizonDays}d`,
      accent: '#0284c7',
      bg: '#e0f2fe',
    },
  ]

  return (
    <AdminLayout
      headerAction={
        <button
          className="page-heading-refresh"
          type="button"
          onClick={loadAlerts}
          disabled={loading}
          style={{
            height: '38px',
            padding: '0 16px',
            borderRadius: '8px',
            border: '1px solid var(--pms-border, #cbd5e1)',
            background: 'var(--pms-surface, #fff)',
            color: 'var(--pms-text, #475569)',
            fontWeight: 600,
            fontSize: '13px',
            cursor: loading ? 'not-allowed' : 'pointer',
            display: 'flex',
            alignItems: 'center',
            gap: '6px',
          }}
        >
          <svg viewBox="0 0 24 24" width="14" height="14" stroke="currentColor" fill="none" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
            <path d="M21.5 2v6h-6M21.34 15.57a10 10 0 1 1-.57-8.38l5.67-5.67" />
          </svg>
          {loading ? 'Refreshing...' : 'Refresh'}
        </button>
      }
      activeLabel="Expiry Alerts"
      title="Expiry Alerts"
      subtitle="Monitor expired and approaching-expiry medicine batches using live backend inventory."
    >
      <div className="expiry-summary-grid" aria-label="Expiry alert summary counts">
        {summaryCards.map((card) => (
          <button
            key={card.key}
            type="button"
            className={`expiry-summary-card ${statusFilter === card.key ? 'is-active' : ''}`}
            style={{ '--card-accent': card.accent }}
            aria-pressed={statusFilter === card.key}
            onClick={() => setStatusFilter(card.key)}
          >
            <div className="expiry-summary-icon" style={{ background: card.bg, color: card.accent }}>
              <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.1" strokeLinecap="round" strokeLinejoin="round">
                <circle cx="12" cy="12" r="10" />
                <line x1="12" y1="8" x2="12" y2="12" />
                <line x1="12" y1="16" x2="12.01" y2="16" />
              </svg>
            </div>
            <div className="expiry-summary-copy">
              <label>{card.label}</label>
              <strong style={{ color: card.accent }}>{card.value}</strong>
              <small>{card.sub}</small>
            </div>
          </button>
        ))}
      </div>

      <section className="branch-panel expiry-inventory-panel" style={{ borderColor: 'var(--pms-border, #c5ebe7)', borderTopColor: 'var(--pms-accent, #0bb5aa)' }}>
        <div className="expiry-filter-bar" aria-label="Expiry alert filters">
          <div className="expiry-filter-field">
            <label htmlFor="exp-filter-pharmacy">Pharmacy</label>
            <select id="exp-filter-pharmacy" value={pharmacyFilter} onChange={(e) => setPharmacyFilter(e.target.value)}>
              <option value="all">All Pharmacies</option>
              {pharmacyOptions.map((p) => (
                <option key={p} value={p}>{p}</option>
              ))}
            </select>
          </div>
          <div className="expiry-filter-field">
            <label htmlFor="exp-filter-branch">Branch</label>
            <select id="exp-filter-branch" value={branchFilter} onChange={(e) => setBranchFilter(e.target.value)}>
              <option value="all">All Branches</option>
              {branchOptions.map((b) => (
                <option key={b} value={b}>{b}</option>
              ))}
            </select>
          </div>
          <div className="expiry-filter-field">
            <label htmlFor="exp-filter-med">Medicine</label>
            <input
              id="exp-filter-med"
              type="search"
              value={medicineFilter}
              onChange={(e) => setMedicineFilter(e.target.value)}
              placeholder="Name or code..."
            />
          </div>
          <div className="expiry-filter-field">
            <label htmlFor="exp-filter-batch">Batch Number</label>
            <input
              id="exp-filter-batch"
              type="search"
              value={batchFilter}
              onChange={(e) => setBatchFilter(e.target.value)}
              placeholder="Batch no..."
            />
          </div>
          <div className="expiry-filter-field">
            <label htmlFor="exp-filter-status">Expiry Status</label>
            <select id="exp-filter-status" value={statusFilter} onChange={(e) => setStatusFilter(e.target.value)}>
              <option value="all">All Alerts</option>
              <option value="expired">Expired</option>
              <option value="expiring-today">Expiring Today</option>
              <option value="within-7">Within 7 Days</option>
              <option value="expiring-soon">Expiring Soon ({expiryHorizonDays}d)</option>
            </select>
          </div>
          <div className="expiry-filter-field">
            <label htmlFor="exp-filter-from">Expiry From</label>
            <input id="exp-filter-from" type="date" value={fromDate} onChange={(e) => setFromDate(e.target.value)} />
          </div>
          <div className="expiry-filter-field">
            <label htmlFor="exp-filter-to">Expiry To</label>
            <input id="exp-filter-to" type="date" value={toDate} onChange={(e) => setToDate(e.target.value)} />
          </div>
          <div>
            <button type="button" className="expiry-clear-btn" onClick={clearFilters}>
              Clear Filters
            </button>
          </div>
        </div>

        {loadError ? (
          <div className="expiry-error-banner" role="alert">
            <span>{loadError}</span>
            <button type="button" className="expiry-clear-btn" onClick={loadAlerts}>Retry</button>
          </div>
        ) : null}

        {loading && !alerts.length ? (
          <div className="expiry-skeleton-list" role="status" aria-label="Loading expiry alerts">
            <div className="expiry-skeleton-row" />
            <div className="expiry-skeleton-row" />
            <div className="expiry-skeleton-row" />
          </div>
        ) : (
          <div className="branch-table-wrap">
            <table className="branch-table">
              <thead>
                <tr>
                  <th>Medicine Name</th>
                  <th>Medicine Code</th>
                  <th>Batch Number</th>
                  <th>Pharmacy</th>
                  <th>Branch</th>
                  <th>Mfg Date</th>
                  <th>Expiry Date</th>
                  <th>Available Qty</th>
                  <th>Days Remaining / Expired</th>
                  <th>Affected Stock Value</th>
                  <th>Expiry Status</th>
                  <th>Recommended Action</th>
                  <th style={{ width: '160px' }}>Actions</th>
                </tr>
              </thead>
              <tbody>
                {filteredItems.length ? (
                  filteredItems.map((item) => (
                    <tr
                      key={item.key}
                      className={item.statusCode === 'expired' ? 'expiry-row-critical' : item.statusCode === 'expiring-today' ? 'expiry-row-today' : undefined}
                    >
                      <td>
                        <div style={{ fontWeight: 700, color: 'var(--pms-text, #1e293b)' }}>{item.medicineName}</div>
                      </td>
                      <td><code>{item.medicineCode}</code></td>
                      <td><code>{item.batchNumber}</code></td>
                      <td>{item.pharmacyName}</td>
                      <td>{item.branchName}</td>
                      <td>{item.manufactureDate}</td>
                      <td>{item.expiryDate}</td>
                      <td><strong>{item.availableQuantity}</strong></td>
                      <td>
                        <span style={{ fontWeight: 600, color: item.daysLeft !== null && item.daysLeft < 0 ? '#dc2626' : '#c2410c' }}>
                          {formatDaysRemainingLabel(item.daysLeft)}
                        </span>
                      </td>
                      <td>{formatMoney(item.affectedValue)}</td>
                      <td>
                        <span className={`expiry-status-pill is-${item.statusTone}`}>
                          {item.statusCode === 'expired' ? 'Critical: Expired' : item.statusLabel}
                        </span>
                      </td>
                      <td style={{ fontSize: '12px' }}>{item.recommendedAction}</td>
                      <td>
                        <RowActions
                          itemName={item.medicineName}
                          onView={() => setViewingItem(item)}
                          onEdit={() => handleAdjustInStock(item)}
                          statusDisabled={!item.batchId}
                          isActive={!item.isQuarantined}
                          onStatus={() => handleQuarantineToggle(item)}
                          onDelete={() => handleDispose(item)}
                        />
                      </td>
                    </tr>
                  ))
                ) : (
                  <tr>
                    <td colSpan="13" style={{ textAlign: 'center', padding: '40px 20px' }}>
                      <div style={{ color: 'var(--pms-muted, #64748b)', fontSize: '15px', fontWeight: 600 }}>
                        No expiry alerts match the selected filters.
                      </div>
                      <div style={{ color: 'var(--pms-muted, #94a3b8)', fontSize: '13px', marginTop: '4px' }}>
                        All active batches are outside the selected expiry filter window.
                      </div>
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
        )}

        {viewingItem && (
          <div className="stock-modal-overlay" onClick={() => setViewingItem(null)}>
            <div className="stock-modal-container" onClick={(e) => e.stopPropagation()} style={{ maxWidth: '580px' }}>
              <div className="stock-modal-header">
                <h2>Batch Expiry Details</h2>
                <button type="button" className="stock-modal-close" onClick={() => setViewingItem(null)}>&times;</button>
              </div>
              <div className="stock-modal-body" style={{ padding: '20px' }}>
                <div style={{ display: 'grid', gridTemplateColumns: 'repeat(2, minmax(0, 1fr))', gap: '14px' }}>
                  <div><label style={{ fontSize: '11px', color: '#64748b', fontWeight: 600, textTransform: 'uppercase' }}>Medicine</label><p style={{ margin: '4px 0 0', fontWeight: 700 }}>{viewingItem.medicineName} ({viewingItem.medicineCode})</p></div>
                  <div><label style={{ fontSize: '11px', color: '#64748b', fontWeight: 600, textTransform: 'uppercase' }}>Batch Number</label><p style={{ margin: '4px 0 0', fontWeight: 700 }}><code>{viewingItem.batchNumber}</code></p></div>
                  <div><label style={{ fontSize: '11px', color: '#64748b', fontWeight: 600, textTransform: 'uppercase' }}>Pharmacy &amp; Branch</label><p style={{ margin: '4px 0 0' }}>{viewingItem.pharmacyName} · {viewingItem.branchName}</p></div>
                  <div><label style={{ fontSize: '11px', color: '#64748b', fontWeight: 600, textTransform: 'uppercase' }}>Available Quantity</label><p style={{ margin: '4px 0 0', fontWeight: 700 }}>{viewingItem.availableQuantity} units</p></div>
                  <div><label style={{ fontSize: '11px', color: '#64748b', fontWeight: 600, textTransform: 'uppercase' }}>Manufacturing Date</label><p style={{ margin: '4px 0 0' }}>{viewingItem.manufactureDate}</p></div>
                  <div><label style={{ fontSize: '11px', color: '#64748b', fontWeight: 600, textTransform: 'uppercase' }}>Expiry Date</label><p style={{ margin: '4px 0 0', fontWeight: 700, color: '#dc2626' }}>{viewingItem.expiryDate}</p></div>
                  <div><label style={{ fontSize: '11px', color: '#64748b', fontWeight: 600, textTransform: 'uppercase' }}>Timeline</label><p style={{ margin: '4px 0 0', fontWeight: 700 }}>{formatDaysRemainingLabel(viewingItem.daysLeft)}</p></div>
                  <div><label style={{ fontSize: '11px', color: '#64748b', fontWeight: 600, textTransform: 'uppercase' }}>Affected Stock Value</label><p style={{ margin: '4px 0 0', fontWeight: 700 }}>{formatMoney(viewingItem.affectedValue)}</p></div>
                  <div style={{ gridColumn: '1 / -1' }}><label style={{ fontSize: '11px', color: '#64748b', fontWeight: 600, textTransform: 'uppercase' }}>Recommended Action</label><p style={{ margin: '4px 0 0', fontWeight: 600 }}>{viewingItem.recommendedAction}</p></div>
                </div>
              </div>
              <div className="stock-modal-footer" style={{ display: 'flex', justifyContent: 'flex-end', gap: '10px', padding: '14px 20px', borderTop: '1px solid var(--pms-border, #e2e8f0)' }}>
                <button type="button" className="stock-btn stock-btn-secondary" onClick={() => setViewingItem(null)}>Close</button>
                <button type="button" className="stock-btn stock-btn-primary" onClick={() => { const it = viewingItem; setViewingItem(null); handleAdjustInStock(it) }}>Adjust in Stock &rarr;</button>
              </div>
            </div>
          </div>
        )}
      </section>
    </AdminLayout>
  )
}
