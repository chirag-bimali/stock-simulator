import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import { chromium } from 'playwright'

const fixtureUrl = process.env.TASK_DESK_FIXTURE_URL
const port = process.env.TASK_DESK_KEYBOARD_PORT ?? '5198'
const baseUrl = fixtureUrl ?? `http://127.0.0.1:${port}`
const fixture = fixtureUrl ? null : spawn(process.execPath, [fileURLToPath(new URL('./task-desk-fixture-server.mjs', import.meta.url))], {
  cwd: fileURLToPath(new URL('../', import.meta.url)),
  env: { ...process.env, PORT: port },
  stdio: 'ignore',
})

async function waitForFixture() {
  if (!fixture) return
  const deadline = Date.now() + 5000
  while (Date.now() < deadline) {
    if (fixture.exitCode !== null) throw new Error(`Local fixture exited with ${fixture.exitCode}. Build first with npm run build.`)
    try {
      const response = await fetch(baseUrl)
      if (response.ok) return
    } catch { /* Wait for the loopback fixture to bind. */ }
    await new Promise(resolve => setTimeout(resolve, 100))
  }
  throw new Error(`Local fixture did not become ready at ${baseUrl}. Build first with npm run build.`)
}

let browser
try {
  await waitForFixture()
  browser = await chromium.launch({ headless: true, args: ['--no-sandbox'] })
  const page = await browser.newPage({ viewport: { width: 390, height: 844 } })
  const errors = []
  page.on('pageerror', error => errors.push(error.message))
  await page.addInitScript(() => {
    window.__bookKeyboardEvents = []
    window.addEventListener('keydown', event => {
      window.__bookKeyboardEvents.push({
        key: event.key,
        prevented: event.defaultPrevented,
        targetLabel: event.target instanceof Element ? event.target.getAttribute('aria-label') : null,
      })
    })
  })

  async function loadBook(levelCount) {
    await page.goto(`${baseUrl}/investor/market?bookDepth=${levelCount}`, { waitUntil: 'networkidle' })
    const toggle = page.getByRole('button', { name: /^(Show|Hide) depth$/ })
    const expanded = await toggle.getAttribute('aria-expanded')
    assert.ok(expanded === 'true' || expanded === 'false', `depth toggle should expose its current state, got ${expanded}`)
    if (expanded !== 'true') await toggle.click()
    assert.equal(await toggle.getAttribute('aria-expanded'), 'true', 'book setup should leave depth expanded')
    await page.getByRole('region', { name: 'Order book levels' }).waitFor()
  }

  async function lastKey() {
    return page.evaluate(() => window.__bookKeyboardEvents.at(-1))
  }

  async function assertKeyboardNotTrapped(sideName, levelCount, empty = false) {
    await loadBook(levelCount)
    const side = page.locator(`.mt-depth-side.mt-${sideName}`)
    if (empty) {
      assert.match(await side.innerText(), /No resting/)
      assert.equal(await side.locator('.mt-level-scroll').count(), 0, `${sideName} empty depth should not render a scroll region`)
      const outer = page.getByRole('region', { name: 'Order book levels' })
      await outer.focus()
      await page.keyboard.press('PageDown')
      assert.equal((await lastKey()).prevented, false, `${sideName} empty depth must not cancel normal page navigation`)
      return
    }

    const region = side.locator('.mt-level-scroll')
    assert.equal(await region.count(), 1)
    const size = await region.evaluate(element => ({ scrollHeight: element.scrollHeight, clientHeight: element.clientHeight }))
    assert.ok(size.scrollHeight <= size.clientHeight, `${sideName} short depth must not overflow: ${JSON.stringify(size)}`)
    await region.focus()
    await page.keyboard.press('PageDown')
    assert.equal((await lastKey()).prevented, false, `${sideName} short depth must not cancel normal page navigation`)
  }

  for (const sideName of ['asks', 'bids']) {
    await assertKeyboardNotTrapped(sideName, 1)
    console.log(`${sideName}: PageDown is not cancelled on a non-overflowing short list`)
  }
  for (const sideName of ['asks', 'bids']) {
    await loadBook(2)
    const region = page.locator(`.mt-depth-side.mt-${sideName} .mt-level-scroll`)
    const quote = region.locator('button.mt-level').first()
    await quote.focus()
    await page.keyboard.press('PageDown')
    const quoteState = await quote.evaluate(element => {
      const item = element.getBoundingClientRect()
      const scroll = element.closest('.mt-level-scroll').getBoundingClientRect()
      return {
        focused: document.activeElement === element,
        visible: item.top >= scroll.top && item.bottom <= scroll.bottom && item.top >= 0 && item.bottom <= innerHeight,
      }
    })
    assert.equal((await lastKey()).prevented, false, `${sideName} short-list quote should not cancel page navigation`)
    assert.ok(quoteState.focused && quoteState.visible, `${sideName} short-list quote should stay visible after PageDown: ${JSON.stringify(quoteState)}`)
    console.log(`${sideName}: a focused quote in a short list stays visible without trapping PageDown`)
  }
  for (const sideName of ['asks', 'bids']) {
    await assertKeyboardNotTrapped(sideName, 0, true)
    console.log(`${sideName}: PageDown is not cancelled on an empty list`)
  }

  for (const sideName of ['asks', 'bids']) {
    await loadBook(60)
    const region = page.locator(`.mt-depth-side.mt-${sideName} .mt-level-scroll`)
    await region.focus()
    const start = await region.evaluate(element => ({ scrollTop: element.scrollTop, scrollHeight: element.scrollHeight, clientHeight: element.clientHeight }))
    assert.ok(start.scrollHeight > start.clientHeight, `${sideName} needs a long overflowing fixture`)

    await page.keyboard.press('Home')
    assert.equal((await lastKey()).prevented, false, `${sideName} Home at the top should not be cancelled`)
    await page.keyboard.press('PageDown')
    assert.equal((await lastKey()).prevented, true, `${sideName} PageDown should be handled while the region can move`)
    assert.ok(await region.evaluate(element => element.scrollTop > 0), `${sideName} PageDown should move the focused region`)
    await page.keyboard.press('PageUp')
    assert.equal((await lastKey()).prevented, true, `${sideName} PageUp should be handled while the region can move`)
    assert.equal(await region.evaluate(element => element.scrollTop), 0, `${sideName} PageUp should return the focused region to the top`)
    await page.keyboard.press('End')
    assert.equal((await lastKey()).prevented, true, `${sideName} End should be handled while the region can move`)
    const end = await region.evaluate(element => ({ scrollTop: element.scrollTop, max: element.scrollHeight - element.clientHeight }))
    assert.ok(Math.abs(end.scrollTop - end.max) <= 1, `${sideName} End should reach the bottom: ${JSON.stringify(end)}`)
    await page.keyboard.press('PageDown')
    assert.equal((await lastKey()).prevented, false, `${sideName} PageDown at the bottom should not be cancelled`)
    console.log(`${sideName}: long region scrolls when focused and does not cancel navigation at its bounds`)
  }

  for (const sideName of ['asks', 'bids']) {
    await loadBook(60)
    const region = page.locator(`.mt-depth-side.mt-${sideName} .mt-level-scroll`)
    const quote = region.locator('button.mt-level').first()
    const label = await quote.getAttribute('aria-label')
    const expectedPrice = label.match(/Set limit price to ([\d.]+)/)?.[1]
    assert.ok(expectedPrice, `quote should retain its accessible price label: ${label}`)
    await quote.focus()
    assert.equal(await quote.evaluate(element => document.activeElement === element), true, `${sideName} quote should be keyboard focused`)
    const visibleBefore = await quote.evaluate(element => {
      const item = element.getBoundingClientRect()
      const scroll = element.closest('.mt-level-scroll').getBoundingClientRect()
      return item.top >= scroll.top && item.bottom <= scroll.bottom && item.top >= 0 && item.bottom <= innerHeight
    })
    assert.equal(visibleBefore, true, `${sideName} focused quote should start visible`)

    const quoteScrollBefore = await region.evaluate(element => element.scrollTop)
    await page.keyboard.press('PageDown')
    const quoteKey = await lastKey()
    assert.equal(quoteKey.targetLabel, label, `${sideName} PageDown event should target the focused quote`)
    assert.equal(quoteKey.prevented, true, `${sideName} focused quote should keep native PageDown from hiding its focus`)
    const afterNavigation = await quote.evaluate(element => {
      const item = element.getBoundingClientRect()
      const scroll = element.closest('.mt-level-scroll').getBoundingClientRect()
      return {
        focused: document.activeElement === element,
        visible: item.top >= scroll.top && item.bottom <= scroll.bottom && item.top >= 0 && item.bottom <= innerHeight,
        item: {top: item.top, bottom: item.bottom},
        viewport: {top: scroll.top, bottom: scroll.bottom},
        scrollTop: element.closest('.mt-level-scroll').scrollTop,
      }
    })
    assert.ok(afterNavigation.focused && afterNavigation.visible, `${sideName} navigation must keep the actual focused quote visible: ${JSON.stringify(afterNavigation)}`)
    assert.equal(afterNavigation.scrollTop, quoteScrollBefore, `${sideName} PageDown should not scroll a focused quote out of view`)
    await page.keyboard.press('Enter')
    assert.equal(await page.locator('dialog[open]').count(), 0, `${sideName} quote selection should update the draft without opening a sheet`)
    await page.locator('.mt-dock').getByRole('button', { name: 'Buy', exact: true }).click()
    const priceInput = page.getByRole('spinbutton', { name: 'Limit price' })
    await priceInput.waitFor({ state: 'visible' })
    assert.equal(await priceInput.inputValue(), expectedPrice, `${sideName} quote should remain selectable with Enter after navigation`)
    console.log(`${sideName}: focused quote stays visible through PageDown and Enter selects ${expectedPrice}`)
  }

  assert.deepEqual(errors, [], `browser page errors: ${errors.join(' | ')}`)
  console.log('Book keyboard regression checks passed in Chromium.')
} finally {
  if (browser) await browser.close()
  if (fixture && fixture.exitCode === null) {
    const stopped = new Promise(resolve => fixture.once('exit', resolve))
    fixture.kill('SIGTERM')
    await stopped
  }
}
