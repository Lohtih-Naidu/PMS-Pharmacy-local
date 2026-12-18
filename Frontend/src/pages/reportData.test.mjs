import test from 'node:test'
import assert from 'node:assert/strict'
import { reportRows, reportDateDefaults, validateReportDates, normalizeReportRow, ADMIN_REPORT_COLUMNS, csvReport } from './reportData.js'

test('current server report collections and casing map without losing zero values', () => {
  const rows = reportRows({ success: true, summary: { totalRevenue: 0 }, pharmacyRevenue: [{ PharmacyId: 7, Revenue: 0, GST: 0 }] }).map(normalizeReportRow)
  assert.deepEqual(rows, [{ pharmacyId: 7, revenue: 0, gst: 0 }])
  assert.deepEqual(reportRows({ data: { Items: [] } }), [])
  const daily = { date: '2026-12-15', totalSales: -10, transactionCount: 1 }
  assert.deepEqual(reportRows({ dailySales: [daily] }), [daily])
  assert.deepEqual(ADMIN_REPORT_COLUMNS['Daily Sales'], Object.keys(daily))
  assert.ok(ADMIN_REPORT_COLUMNS['Payments Report'].includes('refundedAmount'))
})

test('malformed and failed reports are errors rather than successful empty reports', () => {
  for (const response of [null, {}, { data: {} }, { success: false, items: [] }]) assert.throws(() => reportRows(response))
})

test('report dates use India calendar boundaries and reject reversed or missing dates', () => {
  assert.deepEqual(reportDateDefaults(new Date('2026-11-30T20:00:00Z')), { from: '2026-12-01', to: '2026-12-01' })
  assert.throws(() => validateReportDates('2026-12-15', '2026-12-01'))
  assert.throws(() => validateReportDates('', '2026-12-15'))
  assert.doesNotThrow(() => validateReportDates('2026-12-15', '2026-12-15'))
})

test('CSV preserves signed numbers and safely quotes spreadsheet formula text', () => {
  const csv = csvReport(['Name', 'Net'], [['=DANGEROUS()', -10], ['A,"B"', 0]])
  assert.ok(csv.includes('"\'=DANGEROUS()","-10"'))
  assert.ok(csv.includes('"A,""B""","0"'))
})

test('report API reads the actual pharmacyRevenue response and preserves summary and date filters', async () => {
  const { getSuperAdminRevenueReport } = await import('../config/api.js')
  const previousFetch = globalThis.fetch
  const previousSession = globalThis.sessionStorage
  const previousLocal = globalThis.localStorage
  globalThis.sessionStorage = globalThis.localStorage = { getItem: key => key === 'superAdminToken' ? 'report-test-token' : null, setItem() {}, removeItem() {} }
  let called
  globalThis.fetch = async (url, options) => {
    called = { url: String(url), options }
    return { ok: true, status: 200, headers: { get: () => 'application/json' }, json: async () => ({ success: true, summary: { totalRevenue: 0 }, pharmacyRevenue: [{ pharmacyId: 7, pharmacyName: 'Actual pharmacy', revenue: 0 }] }) }
  }
  try {
    const result = await getSuperAdminRevenueReport({ startDate: '2026-12-01', endDate: '2026-12-15', pharmacyId: 7 })
    assert.equal(result.data.length, 1)
    assert.equal(result.data[0].revenue, 0)
    assert.equal(result.summary.totalRevenue, 0)
    const query = new URL(called.url, 'https://example.test').searchParams
    assert.equal(query.get('startDate'), '2026-12-01')
    assert.equal(query.get('endDate'), '2026-12-15')
    assert.equal(query.get('pharmacyId'), '7')
    assert.equal(called.options.cache, 'no-store')
    assert.equal(called.options.headers.Authorization, 'Bearer report-test-token')
  } finally {
    globalThis.fetch = previousFetch
    globalThis.sessionStorage = previousSession
    globalThis.localStorage = previousLocal
  }
})
