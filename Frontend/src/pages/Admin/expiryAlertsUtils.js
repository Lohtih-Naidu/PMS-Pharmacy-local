import {
  DEFAULT_EXPIRY_WARNING_DAYS,
  classifyExpiry,
  expiryDateIso,
  recommendedExpiryAction,
} from '../../components/expiryAlertModel'
import {
  getAdminNotificationSettings,
  getExpiredInventory,
  getInventoryStockDetails,
  getNearExpiryInventoryDetails,
  getPharmacySettings,
} from '../../config/api'

export const EMPTY_EXPIRY_COUNTS = Object.freeze({
  total: 0,
  expired: 0,
  today: 0,
  within7: 0,
  withinHorizon: 0,
})

export function unwrapExpiryArray(response) {
  if (Array.isArray(response)) return response
  if (Array.isArray(response?.data)) return response.data
  if (Array.isArray(response?.data?.items)) return response.data.items
  if (Array.isArray(response?.items)) return response.items
  if (Array.isArray(response?.results)) return response.results
  return []
}

export function readExpiryTenantContext() {
  try {
    const assignment = JSON.parse(
      (typeof sessionStorage !== 'undefined' ? sessionStorage.getItem('pharmacyAdminAssignment') : null) ||
      (typeof localStorage !== 'undefined' ? localStorage.getItem('pharmacyAdminAssignment') : null) ||
      '{}'
    )
    return {
      pharmacyName:
        assignment?.pharmacyName ||
        assignment?.pharmacy?.name ||
        (typeof sessionStorage !== 'undefined' ? sessionStorage.getItem('workingPharmacyName') : null) ||
        (typeof localStorage !== 'undefined' ? localStorage.getItem('workingPharmacyName') : null) ||
        'Assigned Pharmacy',
      branchName:
        assignment?.branchName ||
        assignment?.branchLocation ||
        assignment?.branch?.name ||
        'Main Branch',
    }
  } catch {
    return { pharmacyName: 'Assigned Pharmacy', branchName: 'Main Branch' }
  }
}

export function resolveExpiryHorizonDays(settings = {}, notifData = {}) {
  const configuredDays = Number(
    notifData?.expiryWarningDays ??
    notifData?.ExpiryWarningDays ??
    settings?.expiryAlertHorizonDays ??
    settings?.ExpiryAlertHorizonDays ??
    settings?.expiryAlertDays
  )
  return Number.isFinite(configuredDays) && configuredDays > 0
    ? configuredDays
    : DEFAULT_EXPIRY_WARNING_DAYS
}

function getStockTotalPages(stockRes, pageSize = 100) {
  const pagination = stockRes?.pagination ?? stockRes?.Pagination
  const explicitTotalPages = Number(pagination?.totalPages ?? pagination?.TotalPages)
  if (Number.isFinite(explicitTotalPages) && explicitTotalPages > 0) return explicitTotalPages
  const totalRecords = Number(pagination?.totalRecords ?? pagination?.TotalRecords)
  if (Number.isFinite(totalRecords) && totalRecords > 0) return Math.ceil(totalRecords / pageSize)
  return 1
}

export function buildExpiryAlerts({
  expiredRecords = [],
  nearRecords = [],
  stockRows = [],
  horizon = DEFAULT_EXPIRY_WARNING_DAYS,
  resolvedPharmacy = 'Assigned Pharmacy',
  resolvedBranch = 'Main Branch',
  now = new Date(),
} = {}) {
  const batchMetadataByKey = new Map()
  const medCodeById = new Map()

  for (const med of Array.isArray(stockRows) ? stockRows : []) {
    const medId = String(med?.medicineId ?? med?.MedicineId ?? '')
    const medCode = med?.medicineCode ?? med?.MedicineCode ?? ''
    if (medId && medCode) medCodeById.set(medId, medCode)

    const medBatches = Array.isArray(med?.batches || med?.Batches) ? (med.batches || med.Batches) : []
    for (const batch of medBatches) {
      const bId = batch?.batchId ?? batch?.BatchId ?? batch?.id ?? batch?.Id
      const bNo = String(batch?.batchNumber ?? batch?.BatchNumber ?? '').trim()
      const rawQty = batch?.availablePieces ?? batch?.AvailablePieces ?? batch?.remainingQuantity ?? batch?.RemainingQuantity
      const enriched = {
        medicineId: med?.medicineId ?? med?.MedicineId ?? null,
        medicineCode: medCode,
        medicineName: med?.medicineName ?? med?.MedicineName ?? '',
        batchId: bId,
        batchNumber: bNo,
        manufactureDate: expiryDateIso(batch?.manufactureDate ?? batch?.ManufactureDate ?? ''),
        expiryDate: expiryDateIso(batch),
        purchasePrice: batch?.purchasePrice ?? batch?.PurchasePrice ?? null,
        availableQuantity: rawQty !== undefined && rawQty !== null && rawQty !== '' ? Number(rawQty) : null,
        isQuarantined: Boolean(batch?.isQuarantined ?? batch?.IsQuarantined),
        expiryStatus: batch?.expiryStatus ?? batch?.ExpiryStatus ?? '',
        pharmacyName: batch?.pharmacyName ?? batch?.PharmacyName ?? med?.pharmacyName ?? med?.PharmacyName,
        branchName: batch?.branchName ?? batch?.BranchName ?? med?.branchName ?? med?.BranchName,
      }
      if (bId != null) batchMetadataByKey.set(`id:${bId}`, enriched)
      if (medId && bNo) batchMetadataByKey.set(`med:${medId}|${bNo.toLowerCase()}`, enriched)
    }
  }

  const rawRecords = [
    ...(Array.isArray(expiredRecords) ? expiredRecords : []),
    ...(Array.isArray(nearRecords) ? nearRecords : []),
  ]

  // Include any expired/near-expiry active batches discovered in stock-details if missing from summary routes
  for (const meta of batchMetadataByKey.values()) {
    const cls = classifyExpiry({ ...meta, daysLeft: null }, { warningDays: horizon, now })
    if ((meta.availableQuantity ?? 0) > 0 && (cls.isExpired || cls.isExpiringSoon || cls.isExpiringToday)) {
      rawRecords.push(meta)
    }
  }

  const deduped = new Map()
  for (const raw of rawRecords) {
    const bId = raw?.id ?? raw?.Id ?? raw?.batchId ?? raw?.BatchId ?? null
    const medId = raw?.medicineId ?? raw?.MedicineId ?? null
    const batchNo = String(raw?.batchNumber ?? raw?.BatchNumber ?? raw?.batchNo ?? '').trim()
    const meta =
      (bId != null ? batchMetadataByKey.get(`id:${bId}`) : null) ||
      (medId != null && batchNo ? batchMetadataByKey.get(`med:${medId}|${batchNo.toLowerCase()}`) : null) ||
      null

    const merged = { ...raw, ...meta }
    const qtyRaw =
      (meta?.availableQuantity !== null && meta?.availableQuantity !== undefined
        ? meta.availableQuantity
        : undefined) ??
      merged?.remainingQuantity ??
      merged?.RemainingQuantity ??
      merged?.availablePieces ??
      merged?.AvailablePieces ??
      merged?.quantity ??
      merged?.Quantity ??
      0
    const qty = Number(qtyRaw)
    if (!Number.isFinite(qty) || qty <= 0) continue

    const expIso = expiryDateIso(merged)
    const cls = classifyExpiry({ ...merged, daysLeft: null, expiryDate: expIso }, { warningDays: horizon, now })
    if (cls.isValid || cls.isMissing) continue

    const dedupeKey = bId != null ? `id:${bId}` : `med:${medId || merged.medicineName}|${batchNo || expIso}`
    if (deduped.has(dedupeKey)) continue

    const purchasePriceRaw = merged?.purchasePrice ?? merged?.PurchasePrice ?? meta?.purchasePrice ?? null
    const purchasePrice =
      purchasePriceRaw !== null && purchasePriceRaw !== '' && Number.isFinite(Number(purchasePriceRaw))
        ? Number(purchasePriceRaw)
        : null
    const affectedValue = purchasePrice !== null ? Math.round(qty * purchasePrice * 100) / 100 : null

    deduped.set(dedupeKey, {
      key: dedupeKey,
      batchId: bId ?? meta?.batchId ?? null,
      medicineId: medId,
      medicineName: merged?.medicineName ?? merged?.MedicineName ?? merged?.name ?? 'Medicine',
      medicineCode: merged?.medicineCode ?? merged?.MedicineCode ?? medCodeById.get(String(medId || '')) ?? '—',
      batchNumber: batchNo || '—',
      pharmacyName: merged?.pharmacyName ?? merged?.PharmacyName ?? resolvedPharmacy,
      branchName: merged?.branchName ?? merged?.BranchName ?? resolvedBranch,
      manufactureDate: expiryDateIso(merged?.manufactureDate ?? merged?.ManufactureDate ?? meta?.manufactureDate ?? '') || '—',
      expiryDate: expIso || '—',
      availableQuantity: qty,
      daysLeft: cls.daysLeft,
      purchasePrice,
      affectedValue,
      isQuarantined: Boolean(merged?.isQuarantined ?? merged?.IsQuarantined),
      statusCode: cls.code,
      statusLabel: cls.label,
      statusTone: cls.tone,
      recommendedAction: recommendedExpiryAction({
        daysRemaining: cls.daysLeft,
        isQuarantined: Boolean(merged?.isQuarantined ?? merged?.IsQuarantined),
        quantity: qty,
      }),
    })
  }

  return Array.from(deduped.values()).sort((a, b) => {
    const da = a.daysLeft ?? 9999
    const db = b.daysLeft ?? 9999
    return da - db
  })
}

export function summarizeExpiryAlerts(alerts = [], expiryHorizonDays = DEFAULT_EXPIRY_WARNING_DAYS) {
  const list = Array.isArray(alerts) ? alerts : []
  return {
    total: list.length,
    expired: list.filter((a) => a.daysLeft !== null && a.daysLeft < 0).length,
    today: list.filter((a) => a.daysLeft === 0).length,
    within7: list.filter((a) => a.daysLeft !== null && a.daysLeft >= 0 && a.daysLeft <= 7).length,
    withinHorizon: list.filter((a) => a.daysLeft !== null && a.daysLeft >= 0 && a.daysLeft <= expiryHorizonDays).length,
  }
}

export async function fetchExpiryAlertsSnapshot({ signal, tenant } = {}) {
  const resolvedTenant = tenant || readExpiryTenantContext()
  const [settingsRes, notifSettingsRes] = await Promise.all([
    getPharmacySettings({ strictBackend: true, cache: 'no-store', signal }).catch(() => null),
    getAdminNotificationSettings({ cache: 'no-store', signal }).catch(() => null),
  ])
  if (signal?.aborted) return null

  const settings = settingsRes?.settings || settingsRes?.data?.settings || {}
  const notifData = notifSettingsRes?.data || notifSettingsRes || {}
  const horizon = resolveExpiryHorizonDays(settings, notifData)
  const resolvedPharmacy = settings?.pharmacyName || resolvedTenant.pharmacyName
  const resolvedBranch = settings?.branchLocation || resolvedTenant.branchName

  const pageSize = 100
  const [expiredRes, nearRes, stockDetailsRes] = await Promise.allSettled([
    getExpiredInventory({ authRole: 'pharmacyAdmin', cache: 'no-store', signal }),
    getNearExpiryInventoryDetails({ days: Math.max(horizon, 30) }, { authRole: 'pharmacyAdmin', cache: 'no-store', signal }),
    getInventoryStockDetails({ pageNumber: 1, pageSize }, { authRole: 'pharmacyAdmin', cache: 'no-store', signal }),
  ])
  if (signal?.aborted) return null

  if (expiredRes.status === 'rejected' && nearRes.status === 'rejected' && stockDetailsRes.status === 'rejected') {
    throw expiredRes.reason || nearRes.reason || stockDetailsRes.reason || new Error('Unable to fetch expiry alerts from the backend.')
  }

  const stockRows = stockDetailsRes.status === 'fulfilled' ? [...unwrapExpiryArray(stockDetailsRes.value)] : []
  const totalStockPages = stockDetailsRes.status === 'fulfilled' ? getStockTotalPages(stockDetailsRes.value, pageSize) : 1
  if (totalStockPages > 1) {
    const extraPages = await Promise.allSettled(
      Array.from({ length: totalStockPages - 1 }, (_, i) =>
        getInventoryStockDetails(
          { pageNumber: i + 2, pageSize },
          { authRole: 'pharmacyAdmin', cache: 'no-store', signal }
        )
      )
    )
    if (signal?.aborted) return null
    for (const pRes of extraPages) {
      if (pRes.status === 'fulfilled') stockRows.push(...unwrapExpiryArray(pRes.value))
    }
  }

  const alerts = buildExpiryAlerts({
    expiredRecords: expiredRes.status === 'fulfilled' ? unwrapExpiryArray(expiredRes.value) : [],
    nearRecords: nearRes.status === 'fulfilled' ? unwrapExpiryArray(nearRes.value) : [],
    stockRows,
    horizon,
    resolvedPharmacy,
    resolvedBranch,
  })

  return {
    alerts,
    counts: summarizeExpiryAlerts(alerts, horizon),
    expiryHorizonDays: horizon,
    resolvedPharmacy,
    resolvedBranch,
  }
}
