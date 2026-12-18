export function reportRows(response) {
  if (Array.isArray(response)) return response
  if (!response || typeof response !== 'object') throw new Error('Report server returned an invalid response.')
  if (response.success === false || response.Success === false) throw new Error(response.message || response.Message || 'Report request failed.')
  for (const key of ['pharmacyRevenue', 'PharmacyRevenue', 'items', 'Items', 'dailySales', 'DailySales', 'records', 'Records', 'reports', 'Reports', 'rows', 'Rows', 'results', 'Results', 'logs', 'payments', 'sales']) {
    if (Array.isArray(response[key])) return response[key]
  }
  for (const key of ['data', 'Data']) if (response[key] != null) return reportRows(response[key])
  throw new Error('Report response has no supported row collection. Please check the report API contract.')
}

export function reportDateDefaults(now = new Date()) {
  const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata', year: 'numeric', month: '2-digit', day: '2-digit' }).format(now)
  return { from: `${today.slice(0, 7)}-01`, to: today }
}

export function validateReportDates(from, to) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(from) || !/^\d{4}-\d{2}-\d{2}$/.test(to)) throw new Error('Select a start and end date.')
  if (from > to) throw new Error('Start date must be on or before end date.')
}

export function normalizeReportRow(row) {
  return Object.fromEntries(Object.entries(row).map(([key, value]) => [key === 'GST' ? 'gst' : key.charAt(0).toLowerCase() + key.slice(1), value]))
}

export const ADMIN_REPORT_COLUMNS = {
  'Sales Report': ['date', 'bills', 'gross', 'gst', 'discount', 'net'],
  'Purchase Report': ['id', 'orderNumber', 'supplier', 'orderDate', 'status', 'total'],
  'Daily Sales': ['date', 'totalSales', 'transactionCount'],
  'Payments Report': ['id', 'pharmacyBillId', 'paymentMode', 'transactionId', 'paidAmount', 'refundedAmount', 'status', 'paymentDate'],
  'Stock Summary': ['medicineId', 'name', 'currentStock', 'availableStock', 'reservedStock', 'reorderLevel', 'status'],
  'Stock Movement': ['medicineId', 'transactionType', 'quantity'],
  'Expiry Report': ['medicineId', 'name', 'batchNumber', 'expiryDate', 'remainingQuantity', 'daysLeft', 'status'],
  'Top Selling Products': ['medicineId', 'medicineName', 'quantity', 'sales'],
  'Audit Logs': ['id', 'userId', 'userName', 'action', 'entityName', 'details', 'ipAddress', 'timestamp'],
  'Alerts & Notifications': ['type', 'medicineId', 'medicine', 'message'],
}

export function csvReport(headers, rows) {
  const cell = value => {
    let text = value == null ? '' : String(value)
    if (/^[=+\-@\t\r]/.test(text) && typeof value !== 'number') text = `'${text}`
    return `"${text.replaceAll('"', '""')}"`
  }
  return '\uFEFF' + [headers, ...rows].map(row => row.map(cell).join(',')).join('\r\n')
}
