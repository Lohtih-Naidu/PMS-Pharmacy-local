import test from 'node:test'
import assert from 'node:assert/strict'
import { EMPTY_DASHBOARD_DATA, readDashboardResponse, dashboardSourceResult, dashboardMetrics, verifiedDispenseItems } from './dashboardLiveData.js'

test('failed refresh clears previously successful source values', () => {
  let data = dashboardSourceResult(EMPTY_DASHBOARD_DATA(), 0, { summary: { pendingPrescriptions: 5 } })
  data = dashboardSourceResult(data, 1, { items: [{ id: 9, patientName: 'From server' }] })
  data = dashboardSourceResult(data, 0, null, new Error('Server offline'))
  data = dashboardSourceResult(data, 1, null, new Error('Server offline'))
  assert.equal(data[0], null)
  assert.equal(data[1], null)
  assert.deepEqual(EMPTY_DASHBOARD_DATA(), Array(10).fill(null))
})

test('only explicit summary counts become metrics; lists and unit counts cannot become daily totals', () => {
  assert.deepEqual(dashboardMetrics({ pendingPrescriptions: 0, todayDispenseTransactions: 3, todayDispensedUnits: 99 }), { pending: 0, dispenseTransactions: 3, bills: undefined, returns: undefined })
  assert.equal(dashboardMetrics({ totalBills: [], billsCount: '10' }).bills, undefined)
  assert.equal(dashboardMetrics({ TodayReturns: 0 }).returns, 0)
  assert.equal(dashboardMetrics({ totalBills: -1 }).bills, undefined)
})

test('server errors, missing summaries and malformed lists are not successful empty data', () => {
  for (const response of [null, {}, { summary: {} }, { success: false, summary: { pendingPrescriptions: 5 } }, { data: { success: false, summary: { pendingPrescriptions: 5 } } }]) {
    assert.throws(() => readDashboardResponse(0, response))
  }
  assert.throws(() => readDashboardResponse(1, { count: 16 }))
  assert.deepEqual(readDashboardResponse(1, { Items: [] }), { Items: [] })
  assert.equal(readDashboardResponse(0, { Data: { Summary: { PendingPrescriptions: 0 } } }).summary.PendingPrescriptions, 0)
})

test('recovery replaces unavailable counts only with a valid server response', () => {
  const data = dashboardSourceResult(EMPTY_DASHBOARD_DATA(), 0, { data: { summary: { pendingPrescriptions: 0, totalBills: 12 } } })
  assert.equal(dashboardMetrics(data[0].summary).bills, 12)
  assert.equal(dashboardMetrics(data[0].summary).pending, 0)
})

test('dispensing cannot invent item IDs, quantities or medicine names', () => {
  assert.throws(() => verifiedDispenseItems([{ medicineName: 'Medicine', quantity: 1 }]))
  assert.throws(() => verifiedDispenseItems([{ id: 1, medicineName: 'Medicine' }]))
  assert.throws(() => verifiedDispenseItems([{ id: 1, quantity: 1 }]))
  assert.throws(() => verifiedDispenseItems([]))
  assert.deepEqual(verifiedDispenseItems([{ prescriptionItemId: 5, medicineName: 'Server medicine', quantity: 2 }]), [{ prescriptionItemId: 5, medicineName: 'Server medicine', quantity: 2 }])
})
