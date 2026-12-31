import assert from 'node:assert/strict'
import { test } from 'node:test'
import { spawn } from 'node:child_process'
import { existsSync, mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import path from 'node:path'
import { createServer } from 'vite'

const chrome = process.env.PMS_TEST_CHROME || 'C:/Program Files/Google/Chrome/Application/chrome.exe'

test('normalizeEmailDeliveryStatus accurately maps all statuses without faking Sent or Delivered', async () => {
  const savedStorage = globalThis.localStorage
  const savedSession = globalThis.sessionStorage
  const map = new Map()
  globalThis.localStorage = globalThis.sessionStorage = {
    getItem: (k) => (map.has(k) ? map.get(k) : null),
    setItem: (k, v) => map.set(k, String(v)),
    removeItem: (k) => map.delete(k),
  }
  const viteServer = await createServer({ server: { middlewareMode: true }, appType: 'custom' })
  try {
    const {
      normalizeEmailDeliveryStatus,
      resolveEmailDeliveryLabel,
    } = await viteServer.ssrLoadModule('/src/components/adminNotificationAlerts.js')

    assert.deepEqual(normalizeEmailDeliveryStatus('Pending'), {
    code: 'pending',
    label: 'Pending',
    description: 'Email is waiting for processing.',
    bannerType: 'warning',
    toastType: 'warning',
  })
  assert.equal(normalizeEmailDeliveryStatus('queued').code, 'pending')
  assert.equal(normalizeEmailDeliveryStatus('Processing').code, 'processing')
  assert.equal(normalizeEmailDeliveryStatus('Processing').bannerType, 'info')
  assert.equal(normalizeEmailDeliveryStatus('Sent').code, 'sent')
  assert.equal(normalizeEmailDeliveryStatus('Sent').label, 'Sent')
  assert.equal(normalizeEmailDeliveryStatus('Sent').bannerType, 'success')
  assert.equal(normalizeEmailDeliveryStatus('Delivered').code, 'delivered')
  assert.equal(normalizeEmailDeliveryStatus('Delivered').label, 'Delivered')
  assert.equal(normalizeEmailDeliveryStatus('Failed').code, 'failed')
  assert.equal(normalizeEmailDeliveryStatus('DeadLetter').code, 'failed')
  assert.equal(normalizeEmailDeliveryStatus('bounced').code, 'failed')
  assert.equal(normalizeEmailDeliveryStatus('rejected').code, 'failed')
  assert.equal(normalizeEmailDeliveryStatus('Disabled').code, 'disabled')
  assert.equal(normalizeEmailDeliveryStatus('').code, '')

  assert.equal(resolveEmailDeliveryLabel({ emailStatus: 'Pending' }), 'Pending')
  assert.equal(resolveEmailDeliveryLabel({ emailStatus: 'Processing' }), 'Processing')
  assert.equal(resolveEmailDeliveryLabel({ emailStatus: 'Sent' }), 'Sent to email provider')
  assert.equal(resolveEmailDeliveryLabel({ emailStatus: 'Delivered' }), 'Delivered')
  assert.equal(resolveEmailDeliveryLabel({ emailStatus: 'DeadLetter' }), 'Failed')
  assert.equal(resolveEmailDeliveryLabel({ emailStatus: 'Failed' }), 'Failed')
    assert.equal(resolveEmailDeliveryLabel({ emailStatus: 'Disabled' }), 'Disabled')
  } finally {
    await viteServer.close()
    globalThis.localStorage = savedStorage
    globalThis.sessionStorage = savedSession
  }
})

test('browser: Admin Notification Settings email delivery statuses, 7-day default, double-click guard, and Expired Alerts visibility', { skip: !existsSync(chrome), timeout: 120000 }, async () => {
  const userDataDir = mkdtempSync(path.join(tmpdir(), 'pms-email-status-'))
  const server = await createServer({ server: { host: '127.0.0.1', port: 0, hmr: false, open: false } })
  let browser
  let socket
  try {
    await server.listen()
    const port = server.httpServer.address().port
    browser = spawn(
      chrome,
      [
        '--headless=new',
        '--no-sandbox',
        '--disable-gpu',
        '--no-first-run',
        '--no-default-browser-check',
        '--disable-extensions',
        '--remote-debugging-port=0',
        `--user-data-dir=${userDataDir}`,
        'about:blank',
      ],
      { windowsHide: true, stdio: ['ignore', 'ignore', 'pipe'] }
    )
    const endpoint = await new Promise((resolve, reject) => {
      let output = ''
      const timer = setTimeout(() => reject(new Error('Chrome DevTools timeout')), 15000)
      browser.once('error', reject)
      browser.stderr.on('data', (chunk) => {
        output += chunk.toString()
        const match = output.match(/DevTools listening on (ws:\/\/[^\s]+)/)
        if (match) { clearTimeout(timer); resolve(match[1]) }
      })
    })
    socket = new WebSocket(endpoint)
    await new Promise((resolve, reject) => {
      socket.addEventListener('open', resolve, { once: true })
      socket.addEventListener('error', reject, { once: true })
    })
    let serial = 0
    const pending = new Map()
    const exceptions = []
    socket.addEventListener('message', (event) => {
      const msg = JSON.parse(event.data)
      if (msg.method === 'Runtime.exceptionThrown') exceptions.push(msg.params?.exceptionDetails?.text || 'Uncaught exception')
      if (!msg.id) return
      const req = pending.get(msg.id)
      pending.delete(msg.id)
      clearTimeout(req?.timer)
      if (msg.error) req?.reject(new Error(msg.error.message))
      else req?.resolve(msg.result)
    })
    const call = (method, params = {}, sessionId) =>
      new Promise((resolve, reject) => {
        const id = ++serial
        const timer = setTimeout(() => { pending.delete(id); reject(new Error(`Timeout: ${method}`)) }, 20000)
        pending.set(id, { resolve, reject, timer })
        socket.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }))
      })
    const { targetId } = await call('Target.createTarget', { url: 'about:blank' })
    const { sessionId } = await call('Target.attachToTarget', { targetId, flatten: true })
    const cmd = (method, params) => call(method, params, sessionId)
    await cmd('Page.enable')
    await cmd('Runtime.enable')
    await cmd('Emulation.setDeviceMetricsOverride', { width: 1440, height: 900, deviceScaleFactor: 1, mobile: false })

    function fixture() {
      const pl = btoa(JSON.stringify({ sub: '42', exp: Math.floor(Date.now() / 1000) + 3600 }))
      sessionStorage.setItem('pharmacyAdminToken', `eyJhbGciOiJIUzI1NiJ9.${pl}.sig`)
      sessionStorage.setItem('pharmacyAdminUser', JSON.stringify({ id: 42, name: 'Admin User', email: 'auth.admin@pirnav.test', role: 'pharmacy-admin', pharmacyId: 10, branchId: 1, isPharmacyAssigned: true }))
      sessionStorage.setItem('pharmacyAdminAssignment', JSON.stringify({ isPharmacyAssigned: true, pharmacyId: 10, branchId: 1, pharmacyName: 'Pirnav Pharmacy', branchName: 'Main Branch' }))
      sessionStorage.setItem('workingPharmacyId', '10')
      sessionStorage.setItem('workingBranchId', '1')
      localStorage.setItem('pms_language', 'en')

      window.__testEmailCalls = 0
      window.__nextTestEmailResponse = { status: 200, body: { success: true, emailStatus: 'Pending', message: 'Test email queued successfully' } }
      window.__testEmailDelayMs = 0

      const origFetch = window.fetch.bind(window)
      window.fetch = async (url, options = {}) => {
        const u = new URL(typeof url === 'string' ? url : url.url, location.origin)
        if (!u.pathname.startsWith('/api/')) return origFetch(url, options)
        const method = (options.method || 'GET').toUpperCase()

        if (u.pathname === '/api/pharmacy-admin-auth/permissions') {
          return new Response(JSON.stringify({ success: true, data: { permissions: { Settings: ['view', 'edit'], Notifications: ['view', 'create'], Stock: ['view'], 'Expiry Alerts': ['view'] } } }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/pharmacy-admin-auth/assignment-status') {
          return new Response(JSON.stringify({ success: true, isPharmacyAssigned: true, pharmacyId: 10, branchId: 1, pharmacyName: 'Pirnav Pharmacy' }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/pharmacy/settings') {
          return new Response(JSON.stringify({ success: true, settings: { pharmacyName: 'Pirnav Pharmacy', branchLocation: 'Main Branch', emailAddress: 'store-contact@pirnav.test', lowStockThreshold: 10, isActive: true } }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/admin/notification-settings') {
          const storageKey = '__mockNotifSettings'
          if (method === 'GET') {
            const raw = sessionStorage.getItem(storageKey)
            const s = raw ? JSON.parse(raw) : {
              adminEmail: 'auth.admin@pirnav.test',
              lowStockInApp: true,
              lowStockEmail: true,
              outOfStockInApp: true,
              outOfStockEmail: true,
              nearExpiryInApp: true,
              nearExpiryEmail: true,
              expiredStockInApp: true,
              expiredStockEmail: true,
              purchaseOrderInApp: true,
              purchaseOrderEmail: true,
              stockTransferInApp: true,
              stockTransferEmail: true,
            }
            return new Response(JSON.stringify({ success: true, ...s }), { status: 200, headers: { 'Content-Type': 'application/json' } })
          }
          if (method === 'PUT') {
            const body = JSON.parse(options.body || '{}')
            sessionStorage.setItem(storageKey, JSON.stringify({ adminEmail: 'auth.admin@pirnav.test', ...body }))
            return new Response(JSON.stringify({ success: true, message: 'Notification settings saved successfully' }), { status: 200, headers: { 'Content-Type': 'application/json' } })
          }
        }
        if (u.pathname === '/api/admin/notification-settings/test-email' && method === 'POST') {
          window.__testEmailCalls += 1
          const delay = window.__testEmailDelayMs
          const resp = window.__nextTestEmailResponse
          if (delay > 0) await new Promise((r) => setTimeout(r, delay))
          return new Response(JSON.stringify(resp.body), { status: resp.status, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/inventory/expired') {
          return new Response(JSON.stringify([{ id: 77, medicineId: 5, medicineName: 'Expired Amoxil', batchNumber: 'AMX-OLD', expiryDate: '2026-12-01', remainingQuantity: 14, branchName: 'Main Branch', pharmacyName: 'Pirnav Pharmacy' }]), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/inventory/near-expiry-details') {
          return new Response(JSON.stringify([{ id: 78, medicineId: 6, medicineName: 'Soon Cetirizine', batchNumber: 'CET-SOON', expiryDate: '2027-01-03', remainingQuantity: 22, branchName: 'Main Branch', pharmacyName: 'Pirnav Pharmacy' }]), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/inventory/stock-details') {
          return new Response(JSON.stringify({ pagination: { pageNumber: 1, totalPages: 1 }, data: [] }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname.includes('/branches')) {
          return new Response(JSON.stringify({ branches: [{ id: 1, branchId: 1, name: 'Main Branch', isMainBranch: true, isActive: true }] }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        return new Response(JSON.stringify({ success: true, data: [] }), { status: 200, headers: { 'Content-Type': 'application/json' } })
      }
    }

    await cmd('Page.addScriptToEvaluateOnNewDocument', { source: `(${fixture.toString()})()` })
    const evaluate = async (expression) => {
      const r = await cmd('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true })
      if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text)
      return r.result.value
    }
    const waitFor = async (expression) => {
      const end = Date.now() + 15000
      while (Date.now() < end) {
        try { if (await evaluate(`Boolean(${expression})`)) return } catch {}
        await new Promise((r) => setTimeout(r, 100))
      }
      throw new Error(`Timed out waiting for: ${expression}`)
    }

    // 1. Admin email & 7-day default
    await cmd('Page.navigate', { url: `http://127.0.0.1:${port}/admin/settings?tab=notifications` })
    await waitFor("document.querySelector('#notif-expiry-horizon') && document.querySelector('.admin-notif-meta-value')?.textContent?.includes('auth.admin@pirnav.test')")
    assert.equal(await evaluate("document.querySelector('#notif-expiry-horizon').value"), '7', 'Default expiry warning period must be 7 Days')

    // 2. Rapid double-click guard + Pending status warning banner (never false green success!)
    await evaluate(`(() => {
      window.__testEmailDelayMs = 250;
      window.__nextTestEmailResponse = { status: 200, body: { success: true, emailStatus: 'Pending', message: 'Test email queued successfully' } };
      const btn = [...document.querySelectorAll('button')].find(b => b.textContent.includes('Send Test Email'));
      btn.click();
      btn.click();
    })()`)
    await waitFor("document.querySelector('.admin-notif-banner.is-info')?.textContent.includes('Processing')")
    await waitFor("document.querySelector('.admin-notif-banner.is-warning')?.textContent.includes('Status: Pending')")
    assert.equal(await evaluate('window.__testEmailCalls'), 1, 'Double-click must send only 1 test-email request')
    assert.equal(await evaluate("document.querySelector('.admin-notif-status-pill.is-pending')?.textContent.includes('Pending')"), true)
    assert.equal(await evaluate("document.querySelector('.admin-notif-banner.is-success')"), null, 'Pending must NOT show green success banner')

    // 3. Sent status (provider accepted)
    await evaluate(`(() => {
      window.__testEmailDelayMs = 0;
      window.__nextTestEmailResponse = { status: 200, body: { success: true, emailStatus: 'Sent', message: 'Test email sent successfully' } };
      [...document.querySelectorAll('button')].find(b => b.textContent.includes('Send Test Email')).click();
    })()`)
    await waitFor("document.querySelector('.admin-notif-banner.is-success')?.textContent.includes('Status: Sent')")
    assert.equal(await evaluate("document.querySelector('.admin-notif-status-pill.is-sent')?.textContent.includes('Sent')"), true)

    // 4. Explicit Delivered status (only when backend confirms)
    await evaluate(`(() => {
      window.__nextTestEmailResponse = { status: 200, body: { success: true, emailStatus: 'Delivered', message: 'Test email delivered' } };
      [...document.querySelectorAll('button')].find(b => b.textContent.includes('Send Test Email')).click();
    })()`)
    await waitFor("document.querySelector('.admin-notif-status-pill.is-delivered')?.textContent.includes('Delivered')")

    // 5. Failed / HTTP 500 error message
    await evaluate(`(() => {
      window.__nextTestEmailResponse = { status: 500, body: { success: false, message: 'SMTP authentication failed' } };
      [...document.querySelectorAll('button')].find(b => b.textContent.includes('Send Test Email')).click();
    })()`)
    await waitFor("document.querySelector('.admin-notif-banner.is-error')?.textContent.includes('SMTP authentication failed')")
    assert.equal(await evaluate("document.querySelector('.admin-notif-status-pill.is-failed')?.textContent.includes('Failed')"), true)

    // 6. Save expiry settings (15 days + low/out-of-stock preserved) & reload
    await evaluate(`(() => {
      const sel = document.querySelector('#notif-expiry-horizon');
      Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(sel, '15');
      sel.dispatchEvent(new Event('change', { bubbles: true }));
      document.querySelector('.settings-save-bar button[type=submit]').click();
    })()`)
    await waitFor("document.querySelector('.admin-notif-banner.is-success')?.textContent.includes('saved')")
    await evaluate('window.__reloadFlag = true')
    await cmd('Page.reload')
    await waitFor("!window.__reloadFlag && document.querySelector('#notif-expiry-horizon')?.value === '15'")
    assert.equal(await evaluate("document.querySelector('#toggle-low-stock-inapp').checked"), true)
    assert.equal(await evaluate("document.querySelector('#toggle-out-of-stock-inapp').checked"), true)

    // 7. Expired medicine remains visible in Expiry Alerts with all required fields
    await cmd('Page.navigate', { url: `http://127.0.0.1:${port}/admin/expiry-alerts` })
    await waitFor("document.querySelector('.expiry-row-critical')")
    const expPageText = await evaluate("document.querySelector('.branch-table')?.textContent || ''")
    assert.equal(expPageText.includes('Expired Amoxil'), true)
    assert.equal(expPageText.includes('AMX-OLD'), true)
    assert.equal(expPageText.includes('2026-12-01'), true)
    assert.equal(expPageText.includes('14'), true)
    assert.equal(expPageText.includes('Critical: Expired'), true)
    assert.equal(expPageText.includes('Soon Cetirizine'), true)

    assert.deepEqual(exceptions, [])
  } finally {
    try { socket?.close() } catch {}
    try { browser?.kill() } catch {}
    try { server.httpServer?.closeAllConnections?.() } catch {}
    await server.close()
    try { rmSync(userDataDir, { recursive: true, force: true }) } catch {}
  }
})
