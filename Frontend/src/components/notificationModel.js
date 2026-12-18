export const NOTIFICATION_AUDIENCES = {
  superAdmin: [
    ['all-admins', 'All Admins'],
    ['specific-admin', 'Specific Admin'],
    ['all-pharmacists', 'All Pharmacists'],
    ['specific-pharmacist', 'Specific Pharmacist'],
    ['specific-branch', 'Specific Branch'],
  ],
  pharmacyAdmin: [
    ['all-pharmacists', 'All Pharmacists'],
    ['specific-pharmacist', 'Specific Pharmacist'],
  ],
  pharmacist: [],
}

export function notificationList(response) {
  if (Array.isArray(response)) return response
  if (!response || typeof response !== 'object') return []
  for (const key of [
    'notifications', 'Notifications',
    'items', 'Items',
    'records', 'Records',
    'results', 'Results',
    'recipients', 'Recipients',
    'data', 'Data',
    'value', 'Value',
  ]) {
    const value = response[key]
    if (Array.isArray(value)) return value
    if (value && typeof value === 'object') {
      const nested = notificationList(value)
      if (nested.length) return nested
    }
  }
  return []
}

export function notificationBody(response) {
  if (!response || typeof response !== 'object') return {}
  const inner = response.data ?? response.Data ?? response.value ?? response.Value
  return inner && !Array.isArray(inner) && typeof inner === 'object' ? inner : response
}

export function normalizeNotification(item, folder = 'inbox') {
  const id = item.id ?? item.notificationId ?? item._id ?? item.Id ?? item.NotificationId
  const state = String(item.status ?? item.state ?? item.Status ?? '').toLowerCase()
  const read = item.isRead ?? item.read ?? item.IsRead ?? (state === 'read')
  const sent = folder === 'sent' || state === 'sent'
  const receivedAt = [item.receivedAt, item.received_at, item.ReceivedAt, item.deliveredAt, item.delivered_at, item.DeliveredAt, item.receipt?.receivedAt, item.receipt?.deliveredAt].find((value) => value != null && value !== '')
  const timestamp = (sent ? item.sentAt ?? item.sent_at ?? item.SentAt : receivedAt)
    || item.createdAt || item.created_at || item.CreatedAt || item.CreatedOn
    || item.sentAt || item.timestamp || item.createdDate || item.CreatedDate || item.date || ''
  const category = String(item.category ?? item.Category ?? item.type ?? item.Type ?? '')
  const subscription = item.subscription ?? item.Subscription ?? item.metadata?.subscription ?? item.Metadata?.Subscription ?? item.data?.subscription ?? item.planDetails
  const requestId = item.subscriptionRequestId ?? item.SubscriptionRequestId ?? item.metadata?.subscriptionRequestId ?? item.Metadata?.SubscriptionRequestId ?? item.data?.subscriptionRequestId ?? subscription?.subscriptionRequestId ?? subscription?.id ?? subscription?.Id
  return {
    id: id == null ? '' : String(id),
    title: item.title ?? item.subject ?? item.Title ?? item.Subject ?? 'Pharmacy System Notification',
    message: item.message ?? item.body ?? item.content ?? item.description ?? item.Message ?? item.Body ?? item.Content ?? '',
    status: folder === 'sent' || state === 'sent' ? 'sent' : (read === true || read === 1 || read === 'true' ? 'read' : 'unread'),
    ...(category ? { category } : {}),
    ...(requestId != null ? { subscriptionRequestId: String(requestId) } : {}),
    ...(subscription && typeof subscription === 'object' ? { subscriptionDetails: subscriptionPaymentDetails(subscription) } : {}),
    createdAt: notificationTimestamp(timestamp),
    sender: item.senderName ?? item.SenderName ?? item.sender?.name ?? item.sender ?? item.createdByName ?? item.CreatedByName ?? item.From ?? '',
    recipient: item.recipientName ?? item.RecipientName ?? item.recipient?.name ?? item.audienceLabel ?? item.To ?? '',
  }
}

export function notificationTimestamp(value) {
  if (value == null || value === '') return ''
  // Legacy server timestamps omit their UTC offset. Interpret those ISO/SQL
  // datetime values as UTC; preserve any explicitly supplied Z or offset.
  const source = typeof value === 'string' ? value.trim() : value
  const normalized = typeof source === 'string' && /^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?$/.test(source)
    ? `${source.replace(' ', 'T')}Z` : source
  const date = new Date(normalized)
  return Number.isNaN(date.getTime()) ? '' : date.toISOString()
}

export function recipientRole(audience) {
  return audience === 'specific-admin' ? 'pharmacy-admin' : audience === 'specific-branch' ? 'branch' : 'pharmacist'
}

export function notificationPayload(role, form) {
  if (!NOTIFICATION_AUDIENCES[role]?.some(([value]) => value === form.audience)) throw new Error('This audience is not available for your role.')
  const title = form.title.trim()
  const message = form.message.trim()
  if (!title || !message) throw new Error('Enter a title and message.')
  if (title.length > 200 || message.length > 5000) throw new Error('The title or message exceeds the allowed length.')
  const payload = { title, message, audience: form.audience }
  if (role === 'pharmacyAdmin' && form.sourceNotificationId) payload.sourceNotificationId = String(form.sourceNotificationId)
  if (form.audience.startsWith('specific-')) {
    if (!form.recipientId) throw new Error('Select a recipient before sending.')
    if (form.audience === 'specific-branch') payload.branchId = String(form.recipientId)
    else {
      payload.recipientIds = [String(form.recipientId)]
      payload.recipientRole = recipientRole(form.audience)
      if (form.userId) payload.userId = form.userId
      if (form.pharmacyId) payload.pharmacyId = form.pharmacyId
      if (form.branchId) payload.branchId = form.branchId
    }
  }
  return payload
}

export function notificationError(error, operation = '') {
  if (error?.status === 404 || error?.status === 405 || error?.status === 501) {
    return operation === 'recipients' ? 'Unable to load recipients. Please try again later.' : 'Unable to complete this notification request. Please try again later.'
  }
  return error?.message || 'Unable to load notifications.'
}

// Keep only displayable subscription/payment fields; never retain gateway secrets.
export function subscriptionPaymentDetails(source = {}) {
  if (!source || typeof source !== 'object') source = {}
  const read = (key) => source[key] ?? source[key[0].toUpperCase() + key.slice(1)]
  const payment = read('payment') || {}
  const gateway = read('gateway') || {}
  const money = (value) => String(value).trim() !== '' && value != null && Number.isFinite(Number(value)) && Number(value) >= 0 ? Number(value) : null
  const paise = money(read('quotedAmountPaise'))
  const interval = Number(read('billingIntervalMonths'))
  return {
    id: read('id') ?? read('subscriptionRequestId') ?? '',
    planName: read('planName') || '',
    pharmacyName: read('pharmacyName') || '',
    fullName: read('fullName') || '',
    email: read('email') || '', phone: read('phone') || '', city: read('city') || '',
    branchCount: read('branchCount') ?? null, branchLimit: read('branchLimit') ?? null,
    status: read('status') || '',
    billingFrequency: read('billingCycle') || read('billingFrequency') || (interval === 12 ? 'annual' : interval === 1 ? 'monthly' : ''),
    quotedAmount: paise == null ? money(read('quotedAmountInr')) : paise / 100,
    paidAmount: money(read('paidAmount') ?? payment.paidAmount ?? payment.PaidAmount),
    currency: read('currency') || '',
    paymentStatus: read('paymentStatus') ?? payment.status ?? payment.Status ?? '',
    provider: read('provider') ?? read('gatewayProvider') ?? payment.provider ?? payment.Provider ?? gateway.provider ?? gateway.Provider ?? '',
    environment: read('environment') ?? payment.environment ?? payment.Environment ?? gateway.environment ?? gateway.Environment ?? '',
    orderId: read('orderId') ?? payment.orderId ?? payment.OrderId ?? read('paymentReference') ?? '',
    paymentId: read('paymentId') ?? payment.paymentId ?? payment.PaymentId ?? '',
    paymentMethod: read('paymentMethod') ?? payment.method ?? payment.Method ?? '',
    paidAt: read('paidAt') || payment.paidAt || payment.PaidAt || '',
    createdAt: read('createdAt') || '',
  }
}

export function subscriptionMoney(amount, currency) {
  if (amount == null) return 'Not supplied by server'
  if (!/^[A-Z]{3}$/.test(String(currency))) return String(amount) + ' (currency not supplied)'
  try { return new Intl.NumberFormat('en-IN', { style: 'currency', currency }).format(amount) }
  catch { return String(amount) + ' ' + currency }
}
