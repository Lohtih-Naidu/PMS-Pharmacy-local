import assert from 'node:assert/strict'
import { test } from 'node:test'
import { spawn } from 'node:child_process'
import { existsSync, mkdtempSync } from 'node:fs'
import { tmpdir } from 'node:os'
import path from 'node:path'
import { createServer } from 'vite'
import { DEMO_WORK_EMAIL_REGEX, validateDemoWorkEmail } from './demoEmailValidation.js'

const chrome = process.env.PMS_TEST_CHROME || 'C:/Program Files/Google/Chrome/Application/chrome.exe'

test('validateDemoWorkEmail accepts valid work emails and trims outer whitespace', () => {
  const validEmails = [
    'alice@organization.com',
    'alice123@organization.com',
    'Alice.Smith_24+demo-1@sub.domain.co',
    '  john_doe-2@hospital.org  ',
    'a1%+-@med-pulse.io',
    'user.99@company.in',
  ]
  for (const email of validEmails) {
    assert.equal(validateDemoWorkEmail(email), '', `Expected valid email: ${email}`)
    assert.equal(DEMO_WORK_EMAIL_REGEX.test(email.trim()), true, `Expected regex match: ${email}`)
  }
})

test('validateDemoWorkEmail rejects empty, spaces, leading digits, numeric-only, and malformed formats', () => {
  assert.equal(validateDemoWorkEmail(''), 'Work email address is required.')
  assert.equal(validateDemoWorkEmail('   '), 'Work email address is required.')
  assert.equal(validateDemoWorkEmail(null), 'Work email address is required.')

  assert.equal(validateDemoWorkEmail('alice smith@org.com'), 'Email address must not contain spaces.')
  assert.equal(validateDemoWorkEmail('  alice@org .com  '), 'Email address must not contain spaces.')

  assert.equal(validateDemoWorkEmail('123alice@org.com'), 'Email address must start with a letter.')
  assert.equal(validateDemoWorkEmail('0user@org.com'), 'Email address must start with a letter.')
  assert.equal(validateDemoWorkEmail('123456@org.com'), 'Email address must start with a letter.')
  assert.equal(validateDemoWorkEmail('987654'), 'Email address must start with a letter.')

  const malformed = [
    'alice..bob@org.com',
    'alice.@org.com',
    '.alice@org.com',
    '_alice@org.com',
    '+alice@org.com',
    'aliceorg.com',
    'alice@@org.com',
    'alice@org',
    'alice@org.c',
    'alice@-org.com',
    'alice@org-.com',
    'alice@.org.com',
  ]
  for (const email of malformed) {
    assert.equal(validateDemoWorkEmail(email), 'Please enter a valid email address.', `Expected invalid: ${email}`)
  }
})

test(
  'browser: Request Your Demo Work Email validation across blur, typing, paste, autofill, submit, and responsive layout',
  { skip: !existsSync(chrome), timeout: 90000 },
  async () => {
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
          `--user-data-dir=${mkdtempSync(path.join(tmpdir(), 'pms-demo-email-'))}`,
          'about:blank',
        ],
        { windowsHide: true, stdio: ['ignore', 'ignore', 'pipe'] }
      )

      const endpoint = await new Promise((resolve, reject) => {
        let output = ''
        const timer = setTimeout(() => reject(new Error('Chrome did not expose DevTools endpoint.')), 15000)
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
      const demoApiPayloads = []

      function sendCdp(method, params = {}, sessionId) {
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

      let activeSessionId
      socket.addEventListener('message', async (event) => {
        const message = JSON.parse(event.data)
        if (message.method === 'Runtime.exceptionThrown') {
          runtimeErrors.push(message.params?.exceptionDetails?.text || 'Uncaught exception')
        }
        if (message.method === 'Runtime.consoleAPICalled' && message.params?.type === 'error') {
          const text = (message.params.args || []).map((a) => a.value ?? a.description ?? '').join(' ')
          if (text) consoleErrors.push(text)
        }
        if (message.method === 'Fetch.requestPaused') {
          const { requestId, request } = message.params
          if (request.url.includes('/api/public/demo-requests') && request.method === 'POST') {
            demoApiPayloads.push(JSON.parse(request.postData || '{}'))
            await sendCdp(
              'Fetch.fulfillRequest',
              {
                requestId,
                responseCode: 200,
                responseHeaders: [{ name: 'Content-Type', value: 'application/json' }],
                body: Buffer.from(
                  JSON.stringify({
                    success: true,
                    data: {
                      email: demoApiPayloads[demoApiPayloads.length - 1].email,
                      demoVideoUrl: 'https://example.com/demo',
                    },
                  })
                ).toString('base64'),
              },
              activeSessionId
            )
          } else {
            await sendCdp('Fetch.continueRequest', { requestId }, activeSessionId)
          }
          return
        }
        if (!message.id) return
        const request = pending.get(message.id)
        pending.delete(message.id)
        clearTimeout(request?.timer)
        if (message.error) request?.reject(new Error(message.error.message))
        else request?.resolve(message.result)
      })

      const { targetId } = await sendCdp('Target.createTarget', { url: 'about:blank' })
      const { sessionId } = await sendCdp('Target.attachToTarget', { targetId, flatten: true })
      activeSessionId = sessionId

      await sendCdp('Page.enable', {}, sessionId)
      await sendCdp('Runtime.enable', {}, sessionId)
      await sendCdp('Fetch.enable', { patterns: [{ urlPattern: '*/api/public/demo-requests*', requestStage: 'Request' }] }, sessionId)
      await sendCdp('Emulation.setDeviceMetricsOverride', { width: 1280, height: 860, deviceScaleFactor: 1, mobile: false }, sessionId)
      await sendCdp('Page.navigate', { url: `http://127.0.0.1:${port}/request-demo` }, sessionId)

      async function evaluate(expression) {
        const res = await sendCdp(
          'Runtime.evaluate',
          { expression, awaitPromise: true, returnByValue: true },
          sessionId
        )
        if (res.exceptionDetails) {
          throw new Error(res.exceptionDetails.exception?.description || res.exceptionDetails.text)
        }
        return res.result.value
      }

      // Wait for form render
      for (let i = 0; i < 40; i += 1) {
        const ready = await evaluate(`Boolean(document.querySelector('form.demo-request-form input[name="email"]'))`)
        if (ready) break
        await new Promise((r) => setTimeout(r, 100))
      }

      // Fill required non-email fields cleanly
      await evaluate(`(() => {
        const setVal = (sel, val) => {
          const el = document.querySelector(sel)
          const proto = el.tagName === 'SELECT' ? HTMLSelectElement.prototype : HTMLInputElement.prototype
          Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, val)
          el.dispatchEvent(new Event('input', { bubbles: true }))
          el.dispatchEvent(new Event('change', { bubbles: true }))
        }
        setVal('input[placeholder="Your name"]', 'Alice Johnson')
        setVal('.demo-request-form select', 'Pharmacist')
        setVal('input[placeholder="Pharmacy or hospital name"]', 'City Care Pharmacy')
        setVal('input[type="tel"]', '9876543210')
        const consent = document.querySelector('input[type="checkbox"]')
        if (!consent.checked) consent.click()
      })()`)

      const getEmailState = () =>
        evaluate(`(() => {
          const input = document.querySelector('input[name="email"]')
          const err = document.getElementById('demo-email-error')
          return {
            value: input?.value || '',
            error: err?.textContent || '',
            ariaInvalid: input?.getAttribute('aria-invalid') || '',
          }
        })()`)

      const setReactEmailAndBlur = (val) =>
        evaluate(`(() => {
          const input = document.querySelector('input[name="email"]')
          input.focus()
          Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(input, ${JSON.stringify(val)})
          input.dispatchEvent(new Event('input', { bubbles: true }))
          input.blur()
        })()`)

      // 1. Empty field on blur
      await evaluate(`(() => {
        const input = document.querySelector('input[name="email"]')
        input.focus()
        input.blur()
      })()`)
      assert.equal((await getEmailState()).error, 'Work email address is required.')

      // 2. Leading digit retains typed value (no silent removal) and prevents submission
      await setReactEmailAndBlur('123alice@company.com')
      let state = await getEmailState()
      assert.equal(state.value, '123alice@company.com')
      assert.equal(state.error, 'Email address must start with a letter.')
      assert.equal(state.ariaInvalid, 'true')

      await evaluate(`document.querySelector('form.demo-request-form button[type="submit"]').click()`)
      await new Promise((r) => setTimeout(r, 80))
      assert.equal(demoApiPayloads.length, 0)

      // 3. Numeric-only username
      await setReactEmailAndBlur('998877@company.com')
      assert.equal((await getEmailState()).error, 'Email address must start with a letter.')

      // 4. Invalid formats
      for (const bad of ['alice..bob@company.com', 'alice.@company.com', 'alicecompany.com', 'alice@company']) {
        await setReactEmailAndBlur(bad)
        state = await getEmailState()
        assert.equal(state.error, 'Please enter a valid email address.', `Failed on ${bad}`)
        await evaluate(`document.querySelector('form.demo-request-form button[type="submit"]').click()`)
        await new Promise((r) => setTimeout(r, 40))
        assert.equal(demoApiPayloads.length, 0)
      }

      // 5. Internal space via real user typing on email input (plus verify value isn't dropped silently)
      await evaluate(`(() => {
        const input = document.querySelector('input[name="email"]')
        input.focus()
        Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(input, '')
        input.dispatchEvent(new Event('input', { bubbles: true }))
      })()`)
      await sendCdp('Input.insertText', { text: 'alice smith@company.com' }, sessionId)
      await evaluate(`document.querySelector('input[name="email"]').blur()`)
      state = await getEmailState()
      assert.equal(state.value, 'alice smith@company.com')
      assert.equal(state.error, 'Email address must not contain spaces.')

      // 6. Browser-autofill style direct DOM fill before submit (without blur)
      await evaluate(`(() => {
        const input = document.querySelector('input[name="email"]')
        Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(input, '42autofill@company.com')
        input.dispatchEvent(new Event('input', { bubbles: true }))
      })()`)
      await evaluate(`document.querySelector('form.demo-request-form button[type="submit"]').click()`)
      await new Promise((r) => setTimeout(r, 80))
      assert.equal(demoApiPayloads.length, 0)
      assert.equal((await getEmailState()).error, 'Email address must start with a letter.')

      // 6b. Pasted invalid email triggers immediate validation without blurring
      await evaluate(`(() => {
        const input = document.querySelector('input[name="email"]')
        Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(input, '123paste@company.com')
        input.dispatchEvent(new ClipboardEvent('paste', { bubbles: true }))
      })()`)
      await new Promise((r) => setTimeout(r, 50))
      assert.equal((await getEmailState()).error, 'Email address must start with a letter.')

      // 7. Fixing invalid input (including outer whitespace) automatically clears the error and allows submit
      await evaluate(`(() => {
        const input = document.querySelector('input[name="email"]')
        Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(input, '  Alice2026+demo@Company-Care.org  ')
        input.dispatchEvent(new Event('input', { bubbles: true }))
      })()`)
      state = await getEmailState()
      assert.equal(state.error, '')
      assert.equal(state.ariaInvalid, 'false')

      // Check mobile responsiveness before submit
      await sendCdp('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 2, mobile: true }, sessionId)
      const overflowPx = await evaluate(`document.documentElement.scrollWidth - window.innerWidth`)
      assert.ok(overflowPx <= 1, `Expected no horizontal overflow on mobile, got ${overflowPx}px`)

      // Submit valid form
      await evaluate(`document.querySelector('form.demo-request-form button[type="submit"]').click()`)
      let confirmationVisible = false
      for (let i = 0; i < 30; i += 1) {
        if (demoApiPayloads.length > 0) {
          confirmationVisible = await evaluate(`document.body.innerText.includes('Your demo request is in')`)
          if (confirmationVisible) break
        }
        await new Promise((r) => setTimeout(r, 100))
      }
      assert.equal(demoApiPayloads.length, 1)
      assert.equal(demoApiPayloads[0].email, 'alice2026+demo@company-care.org')
      assert.equal(confirmationVisible, true)

      assert.deepEqual(runtimeErrors, [])
      assert.deepEqual(consoleErrors, [])
    } finally {
      try {
        socket?.close()
      } catch {}
      try {
        browser?.kill('SIGKILL')
      } catch {}
      await server.close()
    }
  }
)
