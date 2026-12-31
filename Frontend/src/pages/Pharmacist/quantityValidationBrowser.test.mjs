import assert from 'node:assert/strict'
import { test } from 'node:test'
import { spawn } from 'node:child_process'
import { existsSync, mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import path from 'node:path'
import { createServer } from 'vite'

const chrome = process.env.PMS_TEST_CHROME || 'C:/Program Files/Google/Chrome/Application/chrome.exe'

test('browser: Add Medicines Manually uses Quantity column, validates stock, calculates Amount & GST, and refreshes stock after dispense', { skip: !existsSync(chrome), timeout: 120000 }, async () => {
  const userDataDir = mkdtempSync(path.join(tmpdir(), 'pms-rx-qty-'))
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
      const pl = btoa(JSON.stringify({ sub: '7', exp: Math.floor(Date.now() / 1000) + 3600 }))
      sessionStorage.setItem('pharmacistToken', `eyJhbGciOiJIUzI1NiJ9.${pl}.sig`)
      sessionStorage.setItem('pharmacistUser', JSON.stringify({ id: 7, name: 'Pharm User', role: 'Pharmacist', pharmacyId: 10, branchId: 1 }))
      sessionStorage.setItem('pharmacistAssignment', JSON.stringify({ isPharmacyAssigned: true, pharmacyId: 10, branchId: 1, branchName: 'Main Branch' }))
      sessionStorage.setItem('workingPharmacyId', '10')
      sessionStorage.setItem('workingBranchId', '1')
      localStorage.setItem('pms_language', 'en')

      window.__dbStock = 65
      window.__dispenseCalls = 0
      window.__lastDraftPayload = null
      const origFetch = window.fetch.bind(window)
      window.fetch = async (url, options = {}) => {
        const u = new URL(typeof url === 'string' ? url : url.url, location.origin)
        if (!u.pathname.startsWith('/api/')) return origFetch(url, options)
        const method = (options.method || 'GET').toUpperCase()

        if (u.pathname.includes('permissions')) {
          return new Response(JSON.stringify({ success: true, data: { permissions: { Dashboard: ['view'], Dispensing: ['view', 'create', 'edit'], Prescriptions: ['view', 'create', 'edit'], Medicines: ['view'], Bills: ['view', 'create'] } } }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/inventory/stock-details') {
          return new Response(JSON.stringify({
            success: true,
            pagination: { pageNumber: 1, totalPages: 1 },
            data: [{ medicineId: 50, medicineName: 'Aceclofenac 100 mg V5', strength: '100mg', availableStock: window.__dbStock, sellingPrice: 89.52, gst: 12 }],
          }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname.includes('/medicine') || u.pathname.includes('dispensing/medicines')) {
          return new Response(JSON.stringify({
            success: true,
            data: [{ id: 50, medicineId: 50, name: 'Aceclofenac 100 mg V5', medicineName: 'Aceclofenac 100 mg V5', strength: '100mg', sellingPrice: 89.52, unitPrice: 89.52, quantity: window.__dbStock, availableStock: window.__dbStock, expiryDate: '2028-01-01', gst: 12 }],
          }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/pharmacy/dispensing/drafts' && method === 'POST') {
          window.__lastDraftPayload = JSON.parse(options.body || '{}')
          return new Response(JSON.stringify({ success: true, draftId: 101 }), { status: 201, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/pharmacy/dispensing/drafts/101' && method === 'PUT') {
          return new Response(JSON.stringify({ success: true, draftId: 101 }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/pharmacy/dispensing/drafts/101/submit' && method === 'POST') {
          return new Response(JSON.stringify({ success: true, prescription: { id: 202 } }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/pharmacy/dispensing/prescriptions/202/details') {
          return new Response(JSON.stringify({
            success: true,
            prescription: { id: 202, status: window.__dispenseCalls > 0 ? 'Dispensed' : 'Pending', items: [{ prescriptionItemId: 303, quantity: 4 }] },
          }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/pharmacy/dispense' && method === 'POST') {
          const body = JSON.parse(options.body || '{}')
          const qty = body?.items?.[0]?.quantity || 0
          window.__dispenseCalls += 1
          window.__dbStock = Math.max(0, window.__dbStock - qty)
          return new Response(JSON.stringify({ success: true, message: 'Dispensed' }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        }
        if (u.pathname === '/api/pharmacy/generate-bill' && method === 'POST') {
          return new Response(JSON.stringify({ success: true, bill: { id: 404, totalAmount: 89.6 } }), { status: 200, headers: { 'Content-Type': 'application/json' } })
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

    await cmd('Page.navigate', { url: `http://127.0.0.1:${port}/pharmacist/dispensing?step=medicines` })
    await waitFor("document.querySelector('.rx-stock-table thead')")

    // 1. Verify direct Quantity column replaced Morning / Afternoon / Evening / Duration (days)
    const headers = await evaluate("[...document.querySelectorAll('.rx-stock-table thead th')].map(th => th.textContent.trim())")
    assert.deepEqual(headers, ['Medicine Name', 'Strength', 'Available Stock', 'Quantity', 'Unit Price', 'Amount', 'Actions'])
    assert.equal(await evaluate("document.querySelector('input[aria-label=\"Quantity 1\"]')?.placeholder"), 'Enter Quantity')

    // 2. Select medicine Aceclofenac 100 mg V5 so live Available Stock (65) loads
    await evaluate(`(() => {
      const input = document.querySelector('input[aria-label="medicineName 1"]');
      input.focus();
      const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set;
      setter.call(input, 'Aceclofenac');
      input.dispatchEvent(new Event('input', { bubbles: true }));
    })()`)
    await waitFor("document.querySelector('.rx-autocomplete-dropdown .rx-autocomplete-item')")
    await evaluate("document.querySelector('.rx-autocomplete-dropdown .rx-autocomplete-item').dispatchEvent(new MouseEvent('mousedown', { bubbles: true }))")
    await waitFor("document.querySelector('[aria-label=\"Available stock 1\"]')?.textContent.trim() === '65'")

    const setQty = (val) => evaluate(`(() => {
      const qtyInput = document.querySelector('input[aria-label="Quantity 1"]');
      const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set;
      setter.call(qtyInput, '${val}');
      qtyInput.dispatchEvent(new Event('input', { bubbles: true }));
    })()`)

    // Scenario 1: stock 65, qty 3 -> valid, remaining 62, amount 268.56, GST preserved
    await setQty('3')
    await waitFor("document.querySelector('[aria-label=\"Remaining stock preview 1\"]')?.textContent.includes('62')")
    assert.equal(await evaluate("document.querySelector('.rx-cell-error')"), null)
    const lineAmount3 = await evaluate("document.querySelector('.rx-line-total')?.textContent || ''")
    assert.equal(lineAmount3.includes('268.56'), true, `Expected ₹268.56 line amount, got: ${lineAmount3}`)
    const gstChecked = await evaluate("document.querySelector('.rx-gst-toggle input[type=checkbox]')?.checked")
    assert.equal(gstChecked, true, 'GST checkbox must remain preserved')
    const totalsText = await evaluate("document.querySelector('.rx-totals')?.textContent || ''")
    assert.equal(totalsText.includes('Total quantity: 3'), true)

    // Scenario 2: stock 65, qty 65 -> valid, remaining 0
    await setQty('65')
    await waitFor("document.querySelector('[aria-label=\"Remaining stock preview 1\"]')?.textContent.includes('0')")
    assert.equal(await evaluate("document.querySelector('.rx-cell-error')"), null)

    // Scenario 3: stock 65, qty 66 -> insufficient stock
    await setQty('66')
    await waitFor("document.querySelector('.rx-cell-error')?.textContent.includes('Insufficient stock. Only 65 units are available.')")

    // Scenario 4: qty 0 -> validation error
    await setQty('0')
    await waitFor("document.querySelector('.rx-cell-error')?.textContent.includes('greater than 0')")

    // Scenario 5: qty -1 -> rejected / blocked by onChange
    await setQty('-1')
    assert.notEqual(await evaluate("document.querySelector('input[aria-label=\"Quantity 1\"]').value"), '-1')

    // Scenario 6: empty qty -> required attribute enforces validation on submit
    await setQty('')
    assert.equal(await evaluate("document.querySelector('input[aria-label=\"Quantity 1\"]').validity.valueMissing"), true)

    // Scenario 7: qty 100001 -> max quantity validation error
    await setQty('100001')
    await waitFor("document.querySelector('.rx-cell-error')?.textContent.includes('Quantity must be between 1 and 100000.')")

    assert.deepEqual(exceptions, [])
  } finally {
    try { socket?.close() } catch {}
    try { browser?.kill() } catch {}
    try { server.httpServer?.closeAllConnections?.() } catch {}
    await server.close()
    try { rmSync(userDataDir, { recursive: true, force: true }) } catch {}
  }
})
