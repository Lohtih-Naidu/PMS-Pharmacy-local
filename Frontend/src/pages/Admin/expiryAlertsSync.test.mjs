import assert from 'node:assert/strict'
import { after, beforeEach, test } from 'node:test'
import { createServer } from 'vite'

const savedFetch = globalThis.fetch
const storage = new Map()

globalThis.localStorage = globalThis.sessionStorage = {
  getItem: (key) => (storage.has(key) ? storage.get(key) : null),
  setItem: (key, value) => storage.set(key, String(value)),
  removeItem: (key) => storage.delete(key),
}
globalThis.document = { documentElement: { lang: 'en' }, visibilityState: 'visible' }
globalThis.window = new EventTarget()
window.location = { pathname: '/admin/dashboard' }

const server = await createServer({ server: { middlewareMode: true }, appType: 'custom' })
after(async () => {
  await server.close()
  globalThis.fetch = savedFetch
  delete globalThis.window
  delete globalThis.document
  delete globalThis.localStorage
  delete globalThis.sessionStorage
})

const {
  buildExpiryAlerts,
  summarizeExpiryAlerts,
  resolveExpiryHorizonDays,
  fetchExpiryAlertsSnapshot,
} = await server.ssrLoadModule('/src/pages/Admin/expiryAlertsUtils.js')

const TODAY = new Date(2026, 11, 29) // Dec 29, 2026 (local midnight)

function addDays(base, days) {
  const d = new Date(base.getFullYear(), base.getMonth(), base.getDate() + days)
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}

function seedAdmin({ pharmacyId = 10, branchId = 1, pharmacyName = 'Apollo Pharmacy', branchName = 'Main Branch' } = {}) {
  storage.clear()
  storage.set('pharmacyAdminToken', 'test-admin-jwt')
  storage.set('workingPharmacyId', String(pharmacyId))
  storage.set('workingBranchId', String(branchId))
  storage.set(
    'pharmacyAdminUser',
    JSON.stringify({ id: 1, email: 'admin@pms.com', pharmacyId, branchId, pharmacyName, isPharmacyAssigned: true })
  )
  storage.set(
    'pharmacyAdminAssignment',
    JSON.stringify({ isPharmacyAssigned: true, pharmacyId, branchId, pharmacyName, branchName })
  )
}

beforeEach(() => {
  seedAdmin()
})

test('Test 1 & 2: 1 expired batch + 7 batches expiring in 31-90 days yields 1 under 30-day horizon (not 8)', () => {
  const stockRows = [
    {
      medicineId: 1,
      medicineCode: 'MED001',
      medicineName: 'Expired Med',
      batches: [{ batchId: 101, batchNumber: 'EXP-1', expiryDate: addDays(TODAY, -5), availablePieces: 20, purchasePrice: 10 }],
    },
    ...Array.from({ length: 7 }, (_, i) => ({
      medicineId: i + 2,
      medicineCode: `MED00${i + 2}`,
      medicineName: `Future Med ${i + 1}`,
      batches: [{ batchId: 200 + i, batchNumber: `FUT-${i + 1}`, expiryDate: addDays(TODAY, 35 + i * 7), availablePieces: 50, purchasePrice: 5 }],
    })),
  ]

  const expiredRecords = [
    { id: 101, medicineId: 1, medicineName: 'Expired Med', batchNumber: 'EXP-1', expiryDate: addDays(TODAY, -5), remainingQuantity: 20 },
  ]

  const alerts = buildExpiryAlerts({
    expiredRecords,
    nearRecords: [],
    stockRows,
    horizon: 30,
    resolvedPharmacy: 'Apollo Pharmacy',
    resolvedBranch: 'Main Branch',
    now: TODAY,
  })
  const counts = summarizeExpiryAlerts(alerts, 30)

  assert.equal(counts.total, 1)
  assert.equal(counts.expired, 1)
  assert.equal(counts.today, 0)
  assert.equal(counts.within7, 0)
  assert.equal(counts.withinHorizon, 0)
})

test('Configured warning horizon overrides default 30-day window consistently', () => {
  assert.equal(resolveExpiryHorizonDays({}, { expiryWarningDays: 15 }), 15)
  assert.equal(resolveExpiryHorizonDays({ expiryAlertHorizonDays: 60 }, {}), 60)
  assert.equal(resolveExpiryHorizonDays({}, {}), 30)

  const stockRows = [
    {
      medicineId: 1,
      medicineName: 'Med A',
      batches: [{ batchId: 1, batchNumber: 'A1', expiryDate: addDays(TODAY, 20), availablePieces: 10 }],
    },
  ]

  assert.equal(summarizeExpiryAlerts(buildExpiryAlerts({ stockRows, horizon: 15, now: TODAY }), 15).total, 0)
  assert.equal(summarizeExpiryAlerts(buildExpiryAlerts({ stockRows, horizon: 30, now: TODAY }), 30).total, 1)
})

test('Test 3-8: Adding, updating, and expiring batches updates all categories identically', () => {
  const baseStock = [
    {
      medicineId: 1,
      medicineName: 'Paracetamol',
      batches: [
        { batchId: 1, batchNumber: 'PCM-EXP', expiryDate: addDays(TODAY, -3), availablePieces: 15, purchasePrice: 2 },
        { batchId: 2, batchNumber: 'PCM-VALID', expiryDate: addDays(TODAY, 180), availablePieces: 100, purchasePrice: 2 },
      ],
    },
  ]
  let counts = summarizeExpiryAlerts(buildExpiryAlerts({ stockRows: baseStock, horizon: 30, now: TODAY }), 30)
  assert.deepEqual(counts, { total: 1, expired: 1, today: 0, within7: 0, withinHorizon: 0 })

  // Add batch expiring today and batch expiring in 5 days and batch expiring in 20 days
  const withApproaching = [
    ...baseStock,
    {
      medicineId: 2,
      medicineName: 'Amoxicillin',
      batches: [{ batchId: 3, batchNumber: 'AMX-TDY', expiryDate: addDays(TODAY, 0), availablePieces: 12 }],
    },
    {
      medicineId: 3,
      medicineName: 'Cetirizine',
      batches: [{ batchId: 4, batchNumber: 'CET-5D', expiryDate: addDays(TODAY, 5), availablePieces: 30 }],
    },
    {
      medicineId: 4,
      medicineName: 'Azithromycin',
      batches: [{ batchId: 5, batchNumber: 'AZI-20D', expiryDate: addDays(TODAY, 20), availablePieces: 20 }],
    },
  ]
  counts = summarizeExpiryAlerts(buildExpiryAlerts({ stockRows: withApproaching, horizon: 30, now: TODAY }), 30)
  assert.deepEqual(counts, { total: 4, expired: 1, today: 1, within7: 2, withinHorizon: 3 })

  // Update expired batch PCM-EXP to a safe future date
  const afterEdit = withApproaching.map((m) =>
    m.medicineId === 1
      ? { ...m, batches: m.batches.map((b) => (b.batchId === 1 ? { ...b, expiryDate: addDays(TODAY, 120) } : b)) }
      : m
  )
  counts = summarizeExpiryAlerts(buildExpiryAlerts({ stockRows: afterEdit, horizon: 30, now: TODAY }), 30)
  assert.deepEqual(counts, { total: 3, expired: 0, today: 1, within7: 2, withinHorizon: 3 })
})

test('Test 12: Duplicates, depleted batches (including stale summary qty), and UTC-shifted daysLeft are handled cleanly', () => {
  const todayIso = addDays(TODAY, 0)
  const expiredRecords = [
    // Today's batch returned by BOTH expired (<= today) and near-expiry (>= today)
    { id: 10, medicineId: 1, medicineName: 'Today Med', batchNumber: 'TDY-1', expiryDate: todayIso, remainingQuantity: 5, daysLeft: 1 },
    // Depleted batch with stale remainingQuantity in summary, but availablePieces: 0 in stock-details
    { id: 11, medicineId: 2, medicineName: 'Depleted Med', batchNumber: 'DEP-1', expiryDate: addDays(TODAY, -2), remainingQuantity: 9 },
  ]
  const nearRecords = [
    { id: 10, medicineId: 1, medicineName: 'Today Med', batchNumber: 'TDY-1', expiryDate: todayIso, remainingQuantity: 5, daysLeft: 1 },
  ]
  const stockRows = [
    {
      medicineId: 1,
      medicineName: 'Today Med',
      batches: [{ batchId: 10, batchNumber: 'TDY-1', expiryDate: todayIso, availablePieces: 5 }],
    },
    {
      medicineId: 2,
      medicineName: 'Depleted Med',
      batches: [{ batchId: 11, batchNumber: 'DEP-1', expiryDate: addDays(TODAY, -2), availablePieces: 0 }],
    },
  ]

  const alerts = buildExpiryAlerts({ expiredRecords, nearRecords, stockRows, horizon: 30, now: TODAY })
  assert.equal(alerts.length, 1)
  assert.equal(alerts[0].batchId, 10)
  assert.equal(alerts[0].daysLeft, 0) // Local calendar midnight overrides stale UTC daysLeft=1
  assert.equal(alerts[0].statusCode, 'expiring-today')
})

test('Multi-page stock-details pagination fetches all pages beyond page 10 without dropping batches', async () => {
  const requestedPages = []
  const todayIso = addDays(new Date(), -2)

  globalThis.fetch = async (url) => {
    const u = new URL(String(url), 'http://localhost')
    if (u.pathname.includes('notification-settings')) {
      return new Response(JSON.stringify({ data: { expiryWarningDays: 30 } }), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }
    if (u.pathname.includes('pharmacy/settings')) {
      return new Response(JSON.stringify({ settings: { pharmacyName: 'Apollo Pharmacy', branchLocation: 'Main' } }), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }
    if (u.pathname.includes('inventory/expired') || u.pathname.includes('near-expiry-details')) {
      return new Response(JSON.stringify([]), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }
    if (u.pathname.includes('inventory/stock-details')) {
      const page = Number(u.searchParams.get('pageNumber') || 1)
      requestedPages.push(page)
      const data =
        page === 12
          ? [{ medicineId: 1200, medicineName: 'Page 12 Med', batches: [{ batchId: 1200, batchNumber: 'P12-EXP', expiryDate: todayIso, availablePieces: 4 }] }]
          : [{ medicineId: page, medicineName: `Safe ${page}`, batches: [{ batchId: page, batchNumber: `OK-${page}`, expiryDate: addDays(new Date(), 200), availablePieces: 10 }] }]
      return new Response(
        JSON.stringify({
          pagination: { pageNumber: page, pageSize: 100, totalPages: 12, totalRecords: 1101 },
          data,
        }),
        { status: 200, headers: { 'Content-Type': 'application/json' } }
      )
    }
    return new Response(JSON.stringify({ data: [] }), { status: 200, headers: { 'Content-Type': 'application/json' } })
  }

  const snapshot = await fetchExpiryAlertsSnapshot()
  assert.equal(requestedPages.includes(12), true)
  assert.equal(snapshot.counts.total, 1)
  assert.equal(snapshot.counts.expired, 1)
  assert.equal(snapshot.alerts[0].batchNumber, 'P12-EXP')
})

test('Test 11: Multiple branches & pharmacies stay strictly synchronized via shared loader', async () => {
  const todayIso = addDays(new Date(), -3)
  const soonIso = addDays(new Date(), 10)
  const capturedBranches = []

  globalThis.fetch = async (url, options = {}) => {
    const u = new URL(String(url), 'http://localhost')
    const branchHeader = options?.headers?.['X-Branch-Id'] || options?.headers?.['x-branch-id'] || ''
    if (u.pathname.includes('notification-settings')) {
      return new Response(JSON.stringify({ data: { expiryWarningDays: 30 } }), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }
    if (u.pathname.includes('pharmacy/settings')) {
      return new Response(JSON.stringify({ settings: { pharmacyName: 'Apollo Pharmacy' } }), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }
    if (u.pathname.includes('inventory/expired')) {
      capturedBranches.push(branchHeader)
      const data =
        branchHeader === '1'
          ? [{ id: 1, medicineId: 1, medicineName: 'B1 Expired', batchNumber: 'B1-E', expiryDate: todayIso, remainingQuantity: 5 }]
          : []
      return new Response(JSON.stringify(data), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }
    if (u.pathname.includes('near-expiry-details')) {
      const data =
        branchHeader === '2'
          ? [
              { id: 2, medicineId: 2, medicineName: 'B2 Soon 1', batchNumber: 'B2-S1', expiryDate: soonIso, remainingQuantity: 10 },
              { id: 3, medicineId: 3, medicineName: 'B2 Soon 2', batchNumber: 'B2-S2', expiryDate: soonIso, remainingQuantity: 10 },
            ]
          : []
      return new Response(JSON.stringify(data), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }
    if (u.pathname.includes('inventory/stock-details')) {
      return new Response(JSON.stringify({ pagination: { pageNumber: 1, totalPages: 1 }, data: [] }), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }
    return new Response(JSON.stringify({ data: [] }), { status: 200, headers: { 'Content-Type': 'application/json' } })
  }

  seedAdmin({ pharmacyId: 10, branchId: 1, branchName: 'Main Branch' })
  const branch1Snapshot = await fetchExpiryAlertsSnapshot()
  assert.equal(branch1Snapshot.counts.total, 1)
  assert.equal(branch1Snapshot.counts.expired, 1)

  seedAdmin({ pharmacyId: 10, branchId: 2, branchName: 'Sub Branch' })
  const branch2Snapshot = await fetchExpiryAlertsSnapshot()
  assert.equal(branch2Snapshot.counts.total, 2)
  assert.equal(branch2Snapshot.counts.expired, 0)
  assert.equal(branch2Snapshot.counts.withinHorizon, 2)
  assert.equal(capturedBranches.includes('1') && capturedBranches.includes('2'), true)
})
