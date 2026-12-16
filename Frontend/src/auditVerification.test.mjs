import assert from 'node:assert/strict'
import { test } from 'node:test'
import { spawn } from 'node:child_process'
import { existsSync, mkdtempSync } from 'node:fs'
import { tmpdir } from 'node:os'
import path from 'node:path'
import { createServer } from 'vite'

const CHROME = process.env.PMS_TEST_CHROME || 'C:/Program Files/Google/Chrome/Application/chrome.exe'
const EDGE = process.env.PMS_TEST_EDGE || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'

async function withBrowser(executablePath, fn) {
  const server = await createServer({ server: { host: '127.0.0.1', port: 0, hmr: false, open: false } })
  let browser
  let socket
  try {
    await server.listen()
    const port = server.httpServer.address().port
    browser = spawn(
      executablePath,
      [
        '--headless=new',
        '--no-sandbox',
        '--disable-gpu',
        '--no-first-run',
        '--no-default-browser-check',
        '--disable-extensions',
        '--remote-debugging-port=0',
        `--user-data-dir=${mkdtempSync(path.join(tmpdir(), 'pms-audit-'))}`,
        'about:blank',
      ],
      { windowsHide: true, stdio: ['ignore', 'ignore', 'pipe'] }
    )

    const endpoint = await new Promise((resolve, reject) => {
      let output = ''
      const timer = setTimeout(() => reject(new Error('Browser did not expose DevTools endpoint.')), 15000)
      browser.once('error', reject)
      browser.stderr.on('data', (chunk) => {
        output += chunk.toString()
        const match = output.match(/DevTools listening on (ws:\/\/[^\s]+)/)
        if (match) {
          clearTimeout(timer)
          resolve(match[1])
        }
      })
    })

    socket = new WebSocket(endpoint)
    await new Promise((resolve, reject) => {
      socket.addEventListener('open', resolve, { once: true })
      socket.addEventListener('error', reject, { once: true })
    })

    let serial = 0
    const pending = new Map()
    const runtimeErrors = []
    const consoleErrors = []

    function cdp(method, params = {}, sessionId) {
      return new Promise((resolve, reject) => {
        const id = ++serial
        const timer = setTimeout(() => {
          pending.delete(id)
          reject(new Error(`Browser command timed out: ${method}`))
        }, 15000)
        pending.set(id, { resolve, reject, timer })
        socket.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }))
      })
    }

    socket.addEventListener('message', (event) => {
      const message = JSON.parse(event.data)
      if (message.method === 'Runtime.exceptionThrown') {
        runtimeErrors.push(message.params?.exceptionDetails?.text || 'Uncaught exception')
      }
      if (message.method === 'Runtime.consoleAPICalled' && message.params?.type === 'error') {
        const text = (message.params.args || []).map((a) => a.value ?? a.description ?? '').join(' ')
        if (text && !/ERR_CONNECTION_REFUSED|Failed to load resource/i.test(text)) consoleErrors.push(text)
      }
      if (!message.id) return
      const request = pending.get(message.id)
      pending.delete(message.id)
      clearTimeout(request?.timer)
      if (message.error) request?.reject(new Error(message.error.message))
      else request?.resolve(message.result)
    })

    const { targetId } = await cdp('Target.createTarget', { url: 'about:blank' })
    const { sessionId } = await cdp('Target.attachToTarget', { targetId, flatten: true })
    await cdp('Page.enable', {}, sessionId)
    await cdp('Runtime.enable', {}, sessionId)

    const evalJs = async (expression) => {
      const res = await cdp('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true }, sessionId)
      if (res.exceptionDetails) {
        throw new Error(res.exceptionDetails.exception?.description || res.exceptionDetails.text)
      }
      return res.result.value
    }

    const waitFor = async (expression, timeoutMs = 10000) => {
      const end = Date.now() + timeoutMs
      while (Date.now() < end) {
        try {
          if (await evalJs(`Boolean(${expression})`)) return
        } catch (err) {
          if (!/navigated|context|closed/i.test(err.message)) throw err
        }
        await new Promise((r) => setTimeout(r, 80))
      }
      throw new Error(`Timed out waiting for: ${expression}`)
    }

    await fn({ port, cdp: (m, p) => cdp(m, p, sessionId), evalJs, waitFor, runtimeErrors, consoleErrors })
    assert.deepEqual(runtimeErrors, [], `Runtime errors: ${runtimeErrors.join('; ')}`)
    assert.deepEqual(consoleErrors, [], `Console errors: ${consoleErrors.join('; ')}`)
  } finally {
    try { socket?.close() } catch {}
    try { browser?.kill('SIGKILL') } catch {}
    await server.close()
  }
}

test('audit unit: getSuperAdminRevenueReport unwraps pharmacyRevenue and exportSuperAdminRevenuePdf escapes XSS', async () => {
  const storage = new Map([['superAdminToken', 'test-sa-token']])
  globalThis.localStorage = globalThis.sessionStorage = {
    getItem: (k) => storage.get(k) ?? null,
    setItem: (k, v) => storage.set(k, String(v)),
    removeItem: (k) => storage.delete(k),
  }
  let writtenHtml = ''
  globalThis.window = Object.assign(new EventTarget(), {
    location: { pathname: '/super-admin/reports' },
    open: () => ({
      document: {
        write: (html) => { writtenHtml = html },
        close: () => {},
      },
      focus: () => {},
      print: () => {},
    }),
  })
  globalThis.document = { documentElement: { lang: 'en' } }
  const savedFetch = globalThis.fetch
  globalThis.fetch = async () => new Response(JSON.stringify({
    pharmacyRevenue: [
      { pharmacyName: 'Apollo <script>alert(1)</script>', adminName: '<img src=x onerror=alert(2)>', revenue: 12500, status: 'Active' },
    ],
  }), { status: 200, headers: { 'Content-Type': 'application/json' } })

  const server = await createServer({ server: { middlewareMode: true }, appType: 'custom' })
  try {
    const { getSuperAdminRevenueReport, exportSuperAdminRevenuePdf } = await server.ssrLoadModule('/src/config/api.js')
    const res = await getSuperAdminRevenueReport()
    assert.equal(res.data.length, 1)
    assert.equal(res.data[0].pharmacyName, 'Apollo <script>alert(1)</script>')

    await exportSuperAdminRevenuePdf([{
      admin: '<img src=x onerror=alert(2)>',
      branch: 'Apollo <script>alert(1)</script>',
      revenue: 12500,
      status: 'Active',
    }])
    assert.equal(writtenHtml.includes('<script>alert(1)</script>'), false)
    assert.equal(writtenHtml.includes('<img src=x'), false)
    assert.equal(writtenHtml.includes('&lt;script&gt;alert(1)&lt;/script&gt;'), true)
  } finally {
    globalThis.fetch = savedFetch
    await server.close()
  }
})

for (const [browserName, exe] of [['Google Chrome', CHROME], ['Microsoft Edge', EDGE]]) {
  test(
    `${browserName}: route protection, auth/checkout/cashfree/audit/XSS fixes, and 7-viewport responsiveness`,
    { skip: !existsSync(exe), timeout: 120000 },
    async () => {
      await withBrowser(exe, async ({ port, cdp, evalJs, waitFor }) => {
        const mockScript = () => {
          window.__calls = []
          window.__failSystemSave = false
          window.__failBankDetails = false
          const fetchOrig = window.fetch.bind(window)
          window.fetch = async (url, options = {}) => {
            const addr = new URL(typeof url === 'string' ? url : url.url, location.origin)
            if (!addr.pathname.startsWith('/api/')) return fetchOrig(url, options)
            const body = options.body && typeof options.body === 'string' ? JSON.parse(options.body) : null
            window.__calls.push({ path: addr.pathname, method: options.method || 'GET', body, headers: options.headers || {} })

            if (addr.pathname === '/api/public/pharmacy-subscription-plans') {
              return new Response(JSON.stringify([
                { id: 1, code: 'starter', name: 'Starter Pharmacy', branchLimit: 3, currency: 'INR', monthlyAmountPaise: 199900, annualAmountPaise: 1999000 },
              ]), { status: 200, headers: { 'Content-Type': 'application/json' } })
            }
            if (addr.pathname === '/api/public/pharmacy-subscriptions/checkout') {
              return new Response(JSON.stringify({ message: 'Mock checkout blocked intentionally after capturing payload' }), { status: 400, headers: { 'Content-Type': 'application/json' } })
            }
            if (addr.pathname === '/api/public/pharmacy-subscription-invitations/accept') {
              return new Response(JSON.stringify({ success: true }), { status: 200, headers: { 'Content-Type': 'application/json' } })
            }
            if (addr.pathname === '/api/pharmacy-super-admin/settings' && options.method === 'PUT' && window.__failSystemSave) {
              return new Response(JSON.stringify({ message: 'Server validation failed' }), { status: 500, headers: { 'Content-Type': 'application/json' } })
            }
            if (addr.pathname === '/api/pharmacy-super-admin/dashboard') {
              return new Response(JSON.stringify({
                data: {
                  summary: { totalPharmacies: 3, totalAdmins: 4, monthlyRevenue: 85000 },
                  medicines: [{ name: 'Paracetamol', quantity: 5, minimumStock: 10 }],
                },
              }), { status: 200, headers: { 'Content-Type': 'application/json' } })
            }
            if (addr.pathname === '/api/pharmacy-super-admin/audit-logs') {
              return new Response(JSON.stringify({
                data: {
                  items: [{ id: 1, userName: 'Admin One', email: 'admin@pms.test', action: 'Login', timestamp: '2026-12-15T10:00:00Z' }],
                  total: 1,
                },
              }), { status: 200, headers: { 'Content-Type': 'application/json' } })
            }
            if (addr.pathname === '/api/pharmacy-super-admin/branches') {
              return new Response(JSON.stringify({ branches: [{ id: 10, branchName: 'Main Branch' }], total: 1 }), { status: 200, headers: { 'Content-Type': 'application/json' } })
            }
            if (addr.pathname === '/api/payment-settings/pharmacy/bank-details' && options.method === 'PUT' && window.__failBankDetails) {
              return new Response(JSON.stringify({ message: 'Invalid IFSC code' }), { status: 400, headers: { 'Content-Type': 'application/json' } })
            }
            return new Response(JSON.stringify({ data: { items: [], unreadCount: 0, configured: true } }), { status: 200, headers: { 'Content-Type': 'application/json' } })
          }
        }
        await cdp('Page.addScriptToEvaluateOnNewDocument', { source: `(${mockScript.toString()})()` })

        // 1. Unauthenticated direct URL access must redirect to /login
        for (const protectedRoute of ['/super-admin/dashboard', '/super-admin/system-settings', '/admin/dashboard', '/admin/settings', '/pharmacist/dashboard', '/pharmacist/bills']) {
          await cdp('Page.navigate', { url: `http://127.0.0.1:${port}${protectedRoute}` })
          await waitFor(`window.location.pathname === '/login'`)
        }

        // 2. Login Create Account navigates to /plan-inquiry
        await waitFor(`document.querySelector('a.create-account-btn')`)
        await evalJs(`document.querySelector('a.create-account-btn').click()`)
        await waitFor(`window.location.pathname === '/plan-inquiry'`)

        // 3. PlanInquiry sends billingCycle='annual', numeric branchCount=2, and reuses idempotencyKey
        await waitFor(`document.querySelector('#inquiry-plan option[value="1"]') && !document.querySelector('.plan-inquiry-submit-btn').disabled`)
        await evalJs(`(() => {
          const fill = (id, val) => {
            const el = document.getElementById(id)
            const proto = el.tagName === 'SELECT' ? HTMLSelectElement.prototype : HTMLInputElement.prototype
            Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, val)
            el.dispatchEvent(new Event(el.tagName === 'SELECT' ? 'change' : 'input', { bubbles: true }))
          }
          const annualBtn = [...document.querySelectorAll('.plan-inquiry-cycle-picker button')].find(b => b.textContent.includes('Annual'))
          annualBtn.click()
          fill('inquiry-name', 'Dr. Rajesh Kumar')
          fill('inquiry-pharmacy', 'Care Pharmacy')
          fill('inquiry-email', 'rajesh@care.in')
          fill('inquiry-phone', '9876543210')
          fill('inquiry-branches', '2-5')
        })()`)
        await evalJs(`document.querySelector('.plan-inquiry-submit-btn').click()`)
        await waitFor(`window.__calls.filter(c => c.path === '/api/public/pharmacy-subscriptions/checkout').length === 1`)
        await evalJs(`document.querySelector('.plan-inquiry-submit-btn').click()`)
        await waitFor(`window.__calls.filter(c => c.path === '/api/public/pharmacy-subscriptions/checkout').length === 2`)
        const checkouts = await evalJs(`window.__calls.filter(c => c.path === '/api/public/pharmacy-subscriptions/checkout')`)
        assert.equal(checkouts[0].body.billingCycle, 'annual')
        assert.equal(checkouts[0].body.branchCount, 2)
        assert.equal(checkouts[0].body.idempotencyKey, checkouts[1].body.idempotencyKey)

        // 4. AcceptInvitation reads #token hash fragment and enforces 12-char min password
        await cdp('Page.navigate', { url: `http://127.0.0.1:${port}/accept-invitation#token=${'a'.repeat(64)}` })
        await waitFor(`document.getElementById('invitation-token')?.value?.length === 64`)
        assert.equal(await evalJs(`document.getElementById('invitation-password').minLength`), 12)

        // 5. Super Admin dashboard renders with medicineRows (stockStatus fix), and SystemSettings strips secrets & surfaces save error
        await evalJs(`(() => {
          sessionStorage.setItem('superAdminToken', 'sa-test-token')
          sessionStorage.setItem('superAdminUser', JSON.stringify({ id: 1, name: 'Super Admin', email: 'sa@pms.test', role: 'SuperAdmin' }))
        })()`)
        await cdp('Page.navigate', { url: `http://127.0.0.1:${port}/super-admin/dashboard` })
        await waitFor(`document.body.innerText.includes('Total Pharmacies')`)

        await cdp('Page.navigate', { url: `http://127.0.0.1:${port}/super-admin/system-settings` })
        await waitFor(`document.querySelector('.settings-tabs button.email')`)
        await evalJs(`(() => {
          window.__failSystemSave = true
          document.querySelector('.settings-tabs button.email').click()
        })()`)
        await waitFor(`document.getElementById('settings-smtpPassword')`)
        await evalJs(`(() => {
          const pw = document.getElementById('settings-smtpPassword')
          Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(pw, 'top-secret-smtp-123')
          pw.dispatchEvent(new Event('input', { bubbles: true }))
          document.querySelector('form.settings-card button[type="submit"]').click()
        })()`)
        await waitFor(`document.querySelector('.settings-alert')?.textContent?.includes('Server validation failed')`)
        const cachedSettings = await evalJs(`localStorage.getItem('pms_system_settings') || ''`)
        assert.equal(cachedSettings.includes('top-secret-smtp-123'), false)

        // 6. Audit Logs preserves logs when backend omits branchId
        await cdp('Page.navigate', { url: `http://127.0.0.1:${port}/super-admin/audit-logs` })
        await waitFor(`document.body.innerText.includes('Admin One')`)
        await evalJs(`(() => {
          const sel = [...document.querySelectorAll('.audit-page select')].find(s => [...s.options].some(o => o.value === '10'))
          if (sel) {
            Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(sel, '10')
            sel.dispatchEvent(new Event('change', { bubbles: true }))
          }
        })()`)
        await new Promise((r) => setTimeout(r, 150))
        assert.equal(await evalJs(`document.body.innerText.includes('Admin One')`), true)

        // 7. Admin Settings preserves cashfreeSecretKey if bank details save fails
        await evalJs(`(() => {
          sessionStorage.setItem('pharmacyAdminToken', 'admin-test-token')
          sessionStorage.setItem('pharmacyAdminUser', JSON.stringify({ id: 2, name: 'Admin', email: 'admin@pms.test', pharmacyId: 10, branchId: 10, role: 'PharmacyAdmin' }))
          sessionStorage.setItem('pharmacyAdminAssignment', JSON.stringify({ pharmacyId: 10, branchId: 10, pharmacyName: 'Care Pharmacy', isPharmacyAssigned: true }))
        })()`)
        await cdp('Page.navigate', { url: `http://127.0.0.1:${port}/admin/settings` })
        await waitFor(`document.querySelectorAll('.settings-tabs button').length >= 6`)
        await evalJs(`(() => {
          window.__failBankDetails = true
          const tabs = [...document.querySelectorAll('.settings-tabs button')]
          tabs.find(t => t.textContent.includes('Payment Gateway')).click()
        })()`)
        await waitFor(`document.getElementById('admin-cashfree-secret')`)
        await evalJs(`(() => {
          const fill = (id, val) => {
            const el = document.getElementById(id)
            Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(el, val)
            el.dispatchEvent(new Event('input', { bubbles: true }))
          }
          fill('admin-cashfree-merchant', 'Care Pharmacy Merchant')
          fill('admin-cashfree-appid', 'APP123')
          fill('admin-cashfree-secret', 'SECRET_KEEP_ME')
          fill('admin-bank-holder', 'Care Pharmacy')
          fill('admin-bank-name', 'SBI')
          fill('admin-bank-ifsc', 'BAD')
          document.querySelector('.admin-payment-savebar button[type="submit"]').click()
        })()`)
        await waitFor(`document.querySelector('.admin-payment-feedback')?.textContent?.includes('Invalid IFSC code')`)
        assert.equal(await evalJs(`document.getElementById('admin-cashfree-secret').value`), 'SECRET_KEEP_ME')

        // 8. Responsive viewport matrix across all 7 widths
        const viewports = [
          [360, 780, true],
          [390, 844, true],
          [768, 1024, false],
          [1024, 768, false],
          [1280, 800, false],
          [1440, 900, false],
          [1920, 1080, false],
        ]
        for (const [width, height, mobile] of viewports) {
          await cdp('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile })
          for (const route of ['/', '/login', '/request-demo', '/super-admin/dashboard', '/admin/dashboard']) {
            await cdp('Page.navigate', { url: `http://127.0.0.1:${port}${route}` })
            await waitFor(`document.body && document.body.innerText.trim().length > 20`)
            const overflow = await evalJs(`document.documentElement.scrollWidth - window.innerWidth`)
            assert.ok(overflow <= 2, `${browserName} ${route} overflowed by ${overflow}px at ${width}x${height}`)
          }
        }
      })
    }
  )
}
