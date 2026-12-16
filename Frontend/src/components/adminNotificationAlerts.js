import {
  getExpiredInventory,
  getLowStockInventory,
  getNearExpiryInventory,
  getOutOfStockInventory,
  getPharmacyAlerts,
  listPurchaseOrders,
  listStockTransfers,
} from '../config/api'
import { hasPermission, readAdminPermissions } from '../config/permissions'

function readTenantNames() {
  if (typeof window === 'undefined') return { pharmacyName: '', branchName: '' }
  try {
    const assignment = JSON.parse(sessionStorage.getItem('pharmacyAdminAssignment') || localStorage.getItem('pharmacyAdminAssignment') || '{}')
    return {
      pharmacyName: assignment?.pharmacyName || assignment?.pharmacy?.name || sessionStorage.getItem('workingPharmacyName') || localStorage.getItem('workingPharmacyName') || '',
      branchName: assignment?.branchName || assignment?.branchLocation || assignment?.branch?.name || '',
    }
  } catch {
    return { pharmacyName: '', branchName: '' }
  }
}

function unwrapArray(response) {
  if (Array.isArray(response)) return response
  if (!response || typeof response !== 'object') return []
  const data = response.data ?? response.Data ?? response
  if (Array.isArray(data)) return data
  for (const key of ['items', 'Items', 'alerts', 'Alerts', 'orders', 'Orders', 'transfers', 'Transfers', 'inventory', 'Inventory', 'results', 'Results', 'records', 'Records']) {
    if (Array.isArray(data?.[key])) return data[key]
    if (Array.isArray(response?.[key])) return response[key]
  }
  return []
}

function formatDateIso(raw) {
  if (!raw) return ''
  const d = new Date(raw)
  return Number.isNaN(d.getTime()) ? String(raw) : d.toISOString().slice(0, 10)
}

function computeDaysLeft(rawDate, explicitDaysLeft) {
  if (explicitDaysLeft !== undefined && explicitDaysLeft !== null && explicitDaysLeft !== '' && Number.isFinite(Number(explicitDaysLeft))) {
    return Number(explicitDaysLeft)
  }
  if (!rawDate) return null
  const exp = new Date(rawDate)
  if (Number.isNaN(exp.getTime())) return null
  const today = new Date()
  today.setHours(0, 0, 0, 0)
  exp.setHours(0, 0, 0, 0)
  return Math.round((exp.getTime() - today.getTime()) / 86400000)
}

export function resolveEmailDeliveryLabel(item = {}) {
  const raw = item.emailDeliveryStatus ?? item.EmailDeliveryStatus ?? item.emailStatus ?? item.EmailStatus ?? item.outboxStatus ?? item.OutboxStatus ?? ''
  const text = String(raw || '').trim()
  if (!text) return ''
  const lower = text.toLowerCase()
  if (lower === 'delivered') return 'Delivered'
  if (lower === 'sent' || lower.includes('provider')) return 'Sent to email provider'
  if (lower === 'failed' || lower === 'error') return 'Failed'
  if (lower === 'disabled' || lower === 'off') return 'Disabled'
  if (lower === 'pending' || lower === 'queued') return 'Pending'
  return text
}

export function inferBackendNotificationMeta(item = {}, rawItem = {}) {
  const src = { ...rawItem, ...item }
  const titleLower = String(src.title || '').toLowerCase()
  const msgLower = String(src.message || '').toLowerCase()
  const typeLower = String(src.category || src.alertType || src.type || src.notificationType || '').toLowerCase()

  let category = 'system'
  if (typeLower.includes('expiry') || typeLower.includes('expired') || titleLower.includes('expir') || msgLower.includes('expir')) {
    category = 'expiry'
  } else if (typeLower.includes('stock') || titleLower.includes('stock') || msgLower.includes('low stock') || msgLower.includes('out of stock') || msgLower.includes('reorder')) {
    category = 'stock'
  } else if (typeLower.includes('purchase') || typeLower.includes('order') || titleLower.includes('purchase order') || /\bpo[-\s#]?\d+/i.test(src.title + ' ' + src.message)) {
    category = 'purchase-orders'
  } else if (typeLower.includes('transfer') || titleLower.includes('transfer') || /\btrf[-\s#]?\d+/i.test(src.title + ' ' + src.message)) {
    category = 'stock-transfers'
  }

  const rawSeverity = String(src.severity || src.Severity || src.priority || '').toLowerCase()
  let severity = 'normal'
  if (rawSeverity === 'critical' || titleLower.includes('expired') || titleLower.includes('out of stock') || msgLower.includes('out of stock')) {
    severity = 'critical'
  } else if (rawSeverity === 'high' || titleLower.includes('low stock') || titleLower.includes('near expiry') || titleLower.includes('overdue') || titleLower.includes('failed') || category === 'stock' || category === 'expiry') {
    severity = 'high'
  }

  return {
    category,
    severity,
    medicineName: src.medicineName || src.MedicineName || src.medicine || src.Medicine || '',
    medicineCode: src.medicineCode || src.MedicineCode || src.code || '',
    batchNumber: src.batchNumber || src.BatchNumber || src.batchNo || src.BatchNo || '',
    pharmacyName: src.pharmacyName || src.PharmacyName || '',
    branchName: src.branchName || src.BranchName || '',
    availableQuantity: src.availableQuantity ?? src.AvailableQuantity ?? src.availableStock ?? src.AvailableStock ?? src.currentStock ?? null,
    minimumStock: src.minimumStock ?? src.MinimumStock ?? src.minStock ?? src.reorderLevel ?? src.ReorderLevel ?? null,
    expiryDate: src.expiryDate || src.ExpiryDate ? formatDateIso(src.expiryDate || src.ExpiryDate) : '',
    daysRemaining: src.daysRemaining ?? src.DaysRemaining ?? src.daysLeft ?? src.DaysLeft ?? null,
    purchaseOrderNumber: src.purchaseOrderNumber || src.PurchaseOrderNumber || src.orderNumber || src.OrderNumber || src.poNumber || '',
    transferNumber: src.transferNumber || src.TransferNumber || src.transferNo || '',
    emailDeliveryStatus: resolveEmailDeliveryLabel(src),
    stockViewTarget: category === 'expiry'
      ? (severity === 'critical' ? 'expired' : 'near')
      : category === 'stock'
      ? (severity === 'critical' ? 'out' : 'low')
      : '',
  }
}

export async function fetchAdminOperationalAlerts({ scope = 'all', signal } = {}) {
  const perms = readAdminPermissions()
  const canStock = hasPermission(perms, 'Stock', 'view')
  const canExpiry = hasPermission(perms, 'Expiry Alerts', 'view') || canStock
  const canPO = hasPermission(perms, 'Purchase Orders', 'view')
  const canTransfer = hasPermission(perms, 'Stock Transfers', 'view')

  const wantStock = (scope === 'all' || scope === 'stock') && canStock
  const wantExpiry = (scope === 'all' || scope === 'expiry') && canExpiry
  const wantPO = (scope === 'all' || scope === 'purchase-orders') && canPO
  const wantTransfer = (scope === 'all' || scope === 'stock-transfers') && canTransfer

  const tenant = readTenantNames()

  const [lowRes, outRes, nearRes, expRes, alertsRes, poRes, trfRes] = await Promise.allSettled([
    wantStock ? getLowStockInventory({ authRole: 'pharmacyAdmin', signal }) : Promise.resolve(null),
    wantStock ? getOutOfStockInventory({ authRole: 'pharmacyAdmin', signal }) : Promise.resolve(null),
    wantExpiry ? getNearExpiryInventory({ authRole: 'pharmacyAdmin', signal }) : Promise.resolve(null),
    wantExpiry ? getExpiredInventory({ authRole: 'pharmacyAdmin', signal }) : Promise.resolve(null),
    (wantStock || wantExpiry) ? getPharmacyAlerts({ authRole: 'pharmacyAdmin', signal }).catch(() => null) : Promise.resolve(null),
    wantPO ? listPurchaseOrders({}, { authRole: 'pharmacyAdmin', signal }) : Promise.resolve(null),
    wantTransfer ? listStockTransfers({}, { authRole: 'pharmacyAdmin', signal }) : Promise.resolve(null),
  ])

  if (signal?.aborted) {
    throw new DOMException('Aborted', 'AbortError')
  }

  const deduped = new Map()
  const addAlert = (alert) => {
    if (!deduped.has(alert.id)) deduped.set(alert.id, alert)
  }

  // 1. Out of Stock -> Critical
  if (outRes.status === 'fulfilled' && outRes.value) {
    for (const item of unwrapArray(outRes.value)) {
      const medId = item.medicineId ?? item.MedicineId ?? item.inventoryId ?? item.id ?? ''
      const medName = item.medicineName ?? item.MedicineName ?? item.name ?? 'Medicine'
      const medCode = item.medicineCode ?? item.MedicineCode ?? item.code ?? ''
      const qty = Number(item.availableStock ?? item.AvailableStock ?? item.currentStock ?? item.quantity ?? 0)
      const minStock = item.minimumStock ?? item.MinimumStock ?? item.reorderLevel ?? item.ReorderLevel ?? null
      addAlert({
        id: `op-out-${medId || medCode || medName}`,
        isOperationalAlert: true,
        category: 'stock',
        severity: 'critical',
        status: 'live',
        title: `Out of Stock: ${medName}`,
        message: `${medName}${medCode ? ` (${medCode})` : ''} has 0 available units in stock.`,
        medicineName: medName,
        medicineCode: medCode,
        batchNumber: item.batchNumber ?? item.BatchNumber ?? '',
        pharmacyName: item.pharmacyName || tenant.pharmacyName,
        branchName: item.branchName || tenant.branchName,
        availableQuantity: Number.isFinite(qty) ? qty : 0,
        minimumStock: minStock,
        createdAt: item.lastUpdated || item.updatedAt || '',
        stockViewTarget: 'out',
        searchTerm: medCode || medName,
        emailDeliveryStatus: resolveEmailDeliveryLabel(item),
      })
    }
  }

  // 2. Low Stock -> High
  if (lowRes.status === 'fulfilled' && lowRes.value) {
    for (const item of unwrapArray(lowRes.value)) {
      const medId = item.medicineId ?? item.MedicineId ?? item.inventoryId ?? item.id ?? ''
      const medName = item.medicineName ?? item.MedicineName ?? item.name ?? 'Medicine'
      const medCode = item.medicineCode ?? item.MedicineCode ?? item.code ?? ''
      const qty = Number(item.availableStock ?? item.AvailableStock ?? item.currentStock ?? item.quantity ?? 0)
      const minStock = item.minimumStock ?? item.MinimumStock ?? item.reorderLevel ?? item.ReorderLevel ?? null
      const isOut = qty <= 0
      addAlert({
        id: `op-${isOut ? 'out' : 'low'}-${medId || medCode || medName}`,
        isOperationalAlert: true,
        category: 'stock',
        severity: isOut ? 'critical' : 'high',
        status: 'live',
        title: `${isOut ? 'Out of Stock' : 'Low Stock'}: ${medName}`,
        message: `Available quantity is ${qty}${minStock != null ? ` (Reorder/Min: ${minStock})` : ''}.`,
        medicineName: medName,
        medicineCode: medCode,
        batchNumber: item.batchNumber ?? item.BatchNumber ?? '',
        pharmacyName: item.pharmacyName || tenant.pharmacyName,
        branchName: item.branchName || tenant.branchName,
        availableQuantity: qty,
        minimumStock: minStock,
        createdAt: item.lastUpdated || item.updatedAt || '',
        stockViewTarget: isOut ? 'out' : 'low',
        searchTerm: medCode || medName,
        emailDeliveryStatus: resolveEmailDeliveryLabel(item),
      })
    }
  }

  // 3. Expired Batches -> Critical
  if (expRes.status === 'fulfilled' && expRes.value) {
    for (const item of unwrapArray(expRes.value)) {
      const medName = item.medicineName ?? item.MedicineName ?? item.name ?? 'Medicine'
      const medCode = item.medicineCode ?? item.MedicineCode ?? item.code ?? ''
      const batchNo = item.batchNumber ?? item.BatchNumber ?? item.batchNo ?? ''
      const expDate = formatDateIso(item.expiryDate ?? item.ExpiryDate)
      const daysLeft = computeDaysLeft(expDate, item.daysLeft ?? item.DaysLeft)
      const qty = item.remainingQuantity ?? item.RemainingQuantity ?? item.quantity ?? item.availableStock ?? null
      addAlert({
        id: `op-exp-${item.id ?? item.batchId ?? `${medName}-${batchNo}`}`,
        isOperationalAlert: true,
        category: 'expiry',
        severity: 'critical',
        status: 'live',
        title: `Expired Medicine: ${medName}`,
        message: `Batch ${batchNo || 'N/A'} expired${expDate ? ` on ${expDate}` : ''}.`,
        medicineName: medName,
        medicineCode: medCode,
        batchNumber: batchNo,
        pharmacyName: item.pharmacyName || tenant.pharmacyName,
        branchName: item.branchName || tenant.branchName,
        availableQuantity: qty,
        expiryDate: expDate,
        daysRemaining: daysLeft,
        createdAt: expDate || '',
        stockViewTarget: 'expired',
        searchTerm: batchNo || medName,
        emailDeliveryStatus: resolveEmailDeliveryLabel(item),
      })
    }
  }

  // 4. Near Expiry Batches -> High
  if (nearRes.status === 'fulfilled' && nearRes.value) {
    for (const item of unwrapArray(nearRes.value)) {
      const medName = item.medicineName ?? item.MedicineName ?? item.name ?? 'Medicine'
      const medCode = item.medicineCode ?? item.MedicineCode ?? item.code ?? ''
      const batchNo = item.batchNumber ?? item.BatchNumber ?? item.batchNo ?? ''
      const expDate = formatDateIso(item.expiryDate ?? item.ExpiryDate)
      const daysLeft = computeDaysLeft(expDate, item.daysLeft ?? item.DaysLeft)
      const isAlreadyExpired = daysLeft !== null && daysLeft <= 0
      const qty = item.remainingQuantity ?? item.RemainingQuantity ?? item.quantity ?? item.availableStock ?? null
      addAlert({
        id: `op-${isAlreadyExpired ? 'exp' : 'near'}-${item.batchId ?? item.id ?? `${medName}-${batchNo}`}`,
        isOperationalAlert: true,
        category: 'expiry',
        severity: isAlreadyExpired ? 'critical' : 'high',
        status: 'live',
        title: `${isAlreadyExpired ? 'Expired Medicine' : 'Near Expiry'}: ${medName}`,
        message: `Batch ${batchNo || 'N/A'} ${isAlreadyExpired ? 'has expired' : `expires in ${daysLeft ?? '?'} day(s)`}${expDate ? ` (${expDate})` : ''}.`,
        medicineName: medName,
        medicineCode: medCode,
        batchNumber: batchNo,
        pharmacyName: item.pharmacyName || tenant.pharmacyName,
        branchName: item.branchName || tenant.branchName,
        availableQuantity: qty,
        minimumStock: item.minimumStock ?? item.MinimumStock ?? null,
        expiryDate: expDate,
        daysRemaining: daysLeft,
        createdAt: expDate || '',
        stockViewTarget: isAlreadyExpired ? 'expired' : 'near',
        searchTerm: batchNo || medName,
        emailDeliveryStatus: resolveEmailDeliveryLabel(item),
      })
    }
  }

  // 5. Fallback /api/pharmacy/alerts (only items not already added above)
  if (alertsRes.status === 'fulfilled' && alertsRes.value) {
    for (const item of unwrapArray(alertsRes.value)) {
      const type = String(item.type ?? item.Type ?? '').toLowerCase()
      const medName = item.medicine ?? item.Medicine ?? item.medicineName ?? 'Medicine'
      const medId = item.medicineId ?? item.MedicineId ?? ''
      const isExpiry = type.includes('expir')
      if (isExpiry && !wantExpiry) continue
      if (!isExpiry && !wantStock) continue
      const isExpired = type === 'expired'
      const idPrefix = isExpired ? 'op-exp' : isExpiry ? 'op-near' : 'op-low'
      const fallbackKey = `${idPrefix}-${medId || medName}`
      const alreadyPresent = Array.from(deduped.keys()).some((k) => k.startsWith(idPrefix) && (k === fallbackKey || deduped.get(k)?.medicineName === medName))
      if (!alreadyPresent) {
        addAlert({
          id: fallbackKey,
          isOperationalAlert: true,
          category: isExpiry ? 'expiry' : 'stock',
          severity: isExpired ? 'critical' : 'high',
          status: 'live',
          title: `${isExpired ? 'Expired Medicine' : isExpiry ? 'Expiry Alert' : 'Low Stock'}: ${medName}`,
          message: item.message ?? item.Message ?? '',
          medicineName: medName,
          pharmacyName: tenant.pharmacyName,
          branchName: tenant.branchName,
          stockViewTarget: isExpired ? 'expired' : isExpiry ? 'near' : 'low',
          searchTerm: medName,
          emailDeliveryStatus: '',
        })
      }
    }
  }

  // 6. Purchase Orders
  if (poRes.status === 'fulfilled' && poRes.value) {
    const todayMs = new Date().setHours(0, 0, 0, 0)
    for (const po of unwrapArray(poRes.value)) {
      const poNumber = po.orderNumber || po.OrderNumber || po.poNumber || po.poNo || (po.id ? `PO-${po.id}` : '')
      if (!poNumber) continue
      const status = String(po.orderStatus || po.status || 'Pending')
      const lowerStatus = status.toLowerCase()
      if (lowerStatus === 'received' || lowerStatus === 'completed') continue
      const expectedMs = po.expectedDate ? new Date(po.expectedDate).getTime() : NaN
      const isOverdue = Number.isFinite(expectedMs) && expectedMs < todayMs && !['received', 'cancelled', 'completed'].includes(lowerStatus)
      addAlert({
        id: `op-po-${po.id || poNumber}`,
        isOperationalAlert: true,
        category: 'purchase-orders',
        severity: isOverdue || lowerStatus === 'cancelled' ? 'high' : 'normal',
        status: 'live',
        title: `${isOverdue ? 'Overdue Purchase Order' : 'Purchase Order Update'}: ${poNumber}`,
        message: `${po.supplierName || po.supplier || 'Supplier'} · ${po.medicineName || 'Order items'} (${status})`,
        medicineName: po.medicineName || '',
        batchNumber: po.batchNumber || po.batchNo || '',
        pharmacyName: tenant.pharmacyName,
        branchName: tenant.branchName,
        availableQuantity: po.orderQuantity ?? po.quantity ?? null,
        purchaseOrderNumber: poNumber,
        createdAt: po.orderDate || po.createdAt || '',
        searchTerm: poNumber,
        emailDeliveryStatus: resolveEmailDeliveryLabel(po),
      })
    }
  }

  // 7. Stock Transfers
  if (trfRes.status === 'fulfilled' && trfRes.value) {
    for (const trf of unwrapArray(trfRes.value)) {
      const transferNumber = trf.transferNumber || trf.transferNo || trf.referenceNumber || (trf.id ? `TRF-${trf.id}` : '')
      if (!transferNumber) continue
      const status = String(trf.status || trf.transferStatus || 'Pending')
      const lowerStatus = status.toLowerCase()
      const isFailedOrCancelled = lowerStatus.includes('fail') || lowerStatus.includes('cancel') || lowerStatus.includes('reject')
      addAlert({
        id: `op-trf-${trf.id || transferNumber}`,
        isOperationalAlert: true,
        category: 'stock-transfers',
        severity: isFailedOrCancelled ? 'high' : 'normal',
        status: 'live',
        title: `${isFailedOrCancelled ? 'Transfer Warning' : 'Stock Transfer Update'}: ${transferNumber}`,
        message: `${trf.medicineName || trf.name || 'Medicine'} · ${trf.fromLocation || trf.fromBranch || 'Source'} → ${trf.toLocation || trf.toBranch || 'Destination'} (${status})`,
        medicineName: trf.medicineName || trf.name || '',
        batchNumber: trf.batchNumber || trf.batchNo || '',
        pharmacyName: tenant.pharmacyName,
        branchName: trf.toLocation || trf.toBranch || tenant.branchName,
        availableQuantity: trf.transferQuantity ?? trf.quantity ?? null,
        transferNumber,
        createdAt: trf.transferDate || trf.createdAt || '',
        searchTerm: transferNumber,
        emailDeliveryStatus: resolveEmailDeliveryLabel(trf),
      })
    }
  }

  const severityOrder = { critical: 0, high: 1, normal: 2 }
  return Array.from(deduped.values()).sort((a, b) => (severityOrder[a.severity] ?? 2) - (severityOrder[b.severity] ?? 2))
}
