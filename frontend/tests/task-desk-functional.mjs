import assert from 'node:assert/strict'
import { mkdir } from 'node:fs/promises'
import { spawn } from 'node:child_process'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { chromium } from 'playwright'

const fixtureUrl = process.env.TASK_DESK_FIXTURE_URL
const baseUrl = fixtureUrl ?? `http://127.0.0.1:${process.env.TASK_DESK_FIXTURE_PORT ?? 5197}`
const screenshotDir = process.env.TASK_DESK_SCREENSHOTS ?? join(process.env.TMPDIR ?? process.cwd(), 'stock-playground-taskdesk-ux-review')
await mkdir(screenshotDir, { recursive: true })

const fixture = fixtureUrl ? null : spawn(process.execPath, [fileURLToPath(new URL('./task-desk-fixture-server.mjs', import.meta.url))], {
  cwd: fileURLToPath(new URL('../', import.meta.url)),
  env: { ...process.env, PORT: new URL(baseUrl).port || '5197' },
  stdio: 'ignore',
})

function contrastRatio(first, second) {
  const luminance = color => {
    const channels = color.match(/[\d.]+/g)?.slice(0, 3).map(Number)
    assert.ok(channels?.length === 3, `expected an RGB color, got ${color}`)
    const linear = channels.map(value => {
      const channel = value / 255
      return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4
    })
    return 0.2126 * linear[0] + 0.7152 * linear[1] + 0.0722 * linear[2]
  }
  const [a, b] = [luminance(first), luminance(second)].sort((left, right) => right - left)
  return (a + 0.05) / (b + 0.05)
}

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
const errors = []

try {
  await waitForFixture()
  browser = await chromium.launch({ headless: true, args: ['--no-sandbox'] })
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 })
  page.on('pageerror', error => errors.push(error.message))
  page.on('console', message => { if (message.type() === 'error') errors.push(message.text()) })

  await page.goto(`${baseUrl}/investor/market`, { waitUntil: 'networkidle' })
  await page.locator('.market-chart svg.mc-plot').waitFor()

  const desktop = await page.evaluate(() => {
    const box = selector => {
      const element = document.querySelector(selector)
      const rect = element.getBoundingClientRect()
      return { x: rect.x, y: rect.y, width: rect.width, height: rect.height }
    }
    const depth = document.querySelector('.mt-depth')
    const main = document.querySelector('main.app-main')
    return {
      book: box('.mt-book'), chart: box('.mt-chart-host'), ticket: box('.mt-ticket'),
      depth: { clientHeight: depth.clientHeight, scrollHeight: depth.scrollHeight, overflowY: getComputedStyle(depth).overflowY },
      gutter: getComputedStyle(main).paddingInlineStart,
      pageWidth: document.documentElement.scrollWidth,
      viewportWidth: innerWidth,
    }
  })
  assert.equal(desktop.gutter, '16px', 'desktop content gutter should be 16px')
  assert.ok(Math.abs(desktop.book.width - 202) <= 1, 'wide desktop order book should use the Task Desk 202px track')
  assert.ok(Math.abs(desktop.chart.width - 880) <= 1, 'wide desktop should recover the 880px chart track')
  assert.ok(Math.abs(desktop.ticket.width - 302) <= 1, 'wide desktop ticket should use the Task Desk 302px track')
  assert.ok(desktop.book.x + desktop.book.width <= desktop.chart.x + 1, 'order book should be left of the chart')
  assert.ok(desktop.chart.x + desktop.chart.width <= desktop.ticket.x + 1, 'ticket should be right of the chart')
  assert.ok(Math.abs(desktop.book.y - desktop.chart.y) <= 1 && Math.abs(desktop.chart.y - desktop.ticket.y) <= 1, 'wide panels should share a top edge')
  assert.ok(Math.abs(desktop.book.height - desktop.chart.height) <= 1, 'book should match the real chart panel height')
  assert.ok(desktop.chart.width >= 460, 'wide desktop chart should retain at least 460px')
  assert.ok(desktop.depth.scrollHeight <= desktop.depth.clientHeight + 1, 'outer order book should not stack all quote levels into one scroll')
  assert.equal(desktop.depth.overflowY, 'hidden', 'the outer book panel should stay fixed while its two sides scroll')
  assert.ok(desktop.pageWidth <= desktop.viewportWidth, 'desktop should not have horizontal page overflow')
  console.log(`1440px layout: book ${Math.round(desktop.book.width)}px, chart ${Math.round(desktop.chart.width)}px, ticket ${Math.round(desktop.ticket.width)}px; depth ${desktop.depth.scrollHeight}px in ${desktop.depth.clientHeight}px`)
  const bookSides = await page.evaluate(() => {
    const inspect = side => {
      const section = document.querySelector(`.mt-depth-side.mt-${side}`)
      const scroll = section?.querySelector('.mt-level-scroll')
      const best = section?.querySelector('.mt-level-best')
      const bounds = section?.getBoundingClientRect()
      const quote = best?.getBoundingClientRect()
      return {
        heading: section?.querySelector('h3')?.innerText.trim(),
        overflowY: scroll ? getComputedStyle(scroll).overflowY : 'missing',
        scrollHeight: scroll?.scrollHeight ?? 0,
        clientHeight: scroll?.clientHeight ?? 0,
        bestLabel: best?.getAttribute('aria-label') ?? '',
        bestVisible: !!(bounds && quote && quote.top >= bounds.top && quote.bottom <= bounds.bottom),
      }
    }
    return { asks: inspect('asks'), bids: inspect('bids') }
  })
  assert.equal(bookSides.asks.heading, 'Asks')
  assert.equal(bookSides.bids.heading, 'Bids')
  assert.equal(bookSides.asks.overflowY, 'auto')
  assert.equal(bookSides.bids.overflowY, 'auto')
  assert.ok(bookSides.asks.scrollHeight > bookSides.asks.clientHeight, 'ask levels should scroll independently')
  assert.ok(bookSides.bids.scrollHeight > bookSides.bids.clientHeight, 'bid levels should scroll independently')
  assert.equal(bookSides.asks.bestLabel, 'Set limit price to 12.51, ask, 2 shares')
  assert.equal(bookSides.bids.bestLabel, 'Set limit price to 12.49, bid, 3 shares')
  assert.ok(bookSides.asks.bestVisible && bookSides.bids.bestVisible, 'best ask and best bid should both be visible without scrolling')

  await page.screenshot({ path: join(screenshotDir, 'market-wide-desktop.png'), fullPage: true })
  await page.getByRole('button', { name: 'Set limit price to 12.51, ask, 2 shares' }).click()
  assert.equal(await page.getByRole('spinbutton', { name: 'Limit price' }).inputValue(), '12.51', 'clicking a quote should set the limit price')
  await page.locator('.mt-sides').getByRole('button', { name: 'Sell' }).click()
  const ticketText = await page.locator('.mt-ticket').innerText()
  assert.match(ticketText, /Shares owned\s+10 shares/)
  assert.match(ticketText, /Available shares\s+3 shares/)

  await page.setViewportSize({ width: 390, height: 844 })
  await page.getByRole('button', { name: 'Investor profile and notifications' }).click()
  const accountDialog = page.locator('#investor-account-dialog')
  await accountDialog.waitFor({ state: 'visible' })
  await page.getByRole('button', { name: 'Sign out', exact: true }).click()
  await page.getByRole('heading', { name: 'Confirm sign out' }).waitFor()
  assert.equal(await page.evaluate(() => localStorage.getItem('stock_playground_token')), 'isolated-local-fixture', 'opening the confirmation must not sign out')
  const staySignedIn = page.getByRole('button', { name: 'Stay signed in', exact: true })
  const confirmSignOut = page.getByRole('button', { name: 'Confirm sign out', exact: true })
  assert.equal(await staySignedIn.evaluate(element => document.activeElement === element), true, 'confirmation should focus the safe Stay signed in action first')
  await page.keyboard.press('Tab')
  assert.equal(await confirmSignOut.evaluate(element => document.activeElement === element), true, 'Tab from Stay signed in should focus Confirm sign out')
  await page.mouse.move(0, 0)
  const confirmFocus = await confirmSignOut.evaluate(element => {
    const style = getComputedStyle(element)
    return {
      focusVisible: element.matches(':focus-visible'),
      outline: style.outlineColor,
      outlineStyle: style.outlineStyle,
      outlineWidth: style.outlineWidth,
      outlineOffset: style.outlineOffset,
      button: style.backgroundColor,
      surface: getComputedStyle(element.closest('.inv-dialog')).backgroundColor,
    }
  })
  assert.equal(confirmFocus.focusVisible, true, 'Confirm sign out should show its keyboard focus ring')
  assert.equal(confirmFocus.outlineStyle, 'solid')
  assert.equal(confirmFocus.outlineWidth, '3px')
  assert.equal(confirmFocus.outlineOffset, '3px', 'focus ring should be outside the red button on the white dialog')
  assert.equal(confirmFocus.button, 'rgb(135, 62, 52)', 'focus styling should keep the accepted red confirmation button')
  const confirmFocusContrast = contrastRatio(confirmFocus.outline, confirmFocus.surface)
  assert.ok(confirmFocusContrast >= 3, `Confirm sign out outside focus ring must contrast with the white dialog by at least 3:1: ${JSON.stringify(confirmFocus)} (${confirmFocusContrast.toFixed(2)}:1)`)
  await page.screenshot({ path: join(screenshotDir, 'investor-sign-out-confirm-focus-390.png') })
  console.log(`390px Confirm sign out focus: outside ring ${confirmFocusContrast.toFixed(2)}:1 against dialog surface`)
  await page.keyboard.press('Shift+Tab')
  assert.equal(await staySignedIn.evaluate(element => document.activeElement === element), true, 'Shift+Tab should return to Stay signed in')
  await page.keyboard.press('Enter')
  await page.getByRole('heading', { name: 'Investor profile' }).waitFor()
  assert.equal(await page.evaluate(() => localStorage.getItem('stock_playground_token')), 'isolated-local-fixture', 'keyboard cancellation must keep the session')
  await page.getByRole('button', { name: 'Sign out', exact: true }).click()
  await page.getByRole('button', { name: 'Confirm sign out', exact: true }).waitFor()
  await page.keyboard.press('Tab')
  assert.equal(await confirmSignOut.evaluate(element => document.activeElement === element), true, 'confirmed sign-out path should remain keyboard reachable')
  await page.keyboard.press('Enter')
  await page.waitForURL('**/login')
  assert.equal(await page.evaluate(() => localStorage.getItem('stock_playground_token')), null, 'confirmed sign out should clear only the local fixture session')
  console.log('sign-out overlay: keyboard Tab -> confirm; Shift+Tab -> safe cancel keeps session; re-open and Enter confirms -> local /login')

  await page.goto(`${baseUrl}/investor/orders`, { waitUntil: 'networkidle' })
  await page.getByRole('heading', { name: 'Active orders (2)' }).waitFor()
  await page.setViewportSize({ width: 390, height: 900 })
  const mobilePlacement = await page.evaluate(() => {
    const mobileLists = [...document.querySelectorAll('.task-orders-mobile')]
    return mobileLists.map(list => {
      const time = list.querySelector('li time')
      return { label: time?.textContent?.trim() ?? '', dateTime: time?.getAttribute('datetime') ?? '' }
    })
  })
  assert.equal(mobilePlacement.length, 2, 'active and history should each use their narrow card list')
  assert.deepEqual(mobilePlacement.map(time => time.dateTime), ['2026-12-24T05:30:00Z', '2026-12-24T05:30:00Z'], 'mobile cards should expose the existing placement timestamp for active and history orders')
  assert.ok(mobilePlacement.every(time => time.label.startsWith('Placed ')), `mobile timestamps should have a compact Placed label: ${JSON.stringify(mobilePlacement)}`)
  await page.setViewportSize({ width: 1440, height: 900 })

  for (const width of [390, 1024]) {
    await page.setViewportSize({ width, height: 900 })
    const switcher = page.getByRole('button', { name: /Switch investor page/ })
    await page.locator('.inv-brand').focus()
    await page.keyboard.press('Tab')
    assert.equal(await switcher.evaluate(element => document.activeElement === element), true, `${width}px page switcher should receive keyboard focus`)
    const headerFocus = await switcher.evaluate(element => {
      const style = getComputedStyle(element)
      return { focusVisible: element.matches(':focus-visible'), outline: style.outlineColor, background: getComputedStyle(element.closest('.inv-header')).backgroundColor }
    })
    assert.equal(headerFocus.focusVisible, true, `${width}px page switcher should show its keyboard focus ring`)
    assert.equal(headerFocus.outline, 'rgb(161, 230, 213)', `${width}px dark header should retain the mint focus ring`)
    const headerContrast = contrastRatio(headerFocus.outline, headerFocus.background)
    assert.ok(headerContrast >= 3, `${width}px header focus should contrast with the dark header: ${JSON.stringify(headerFocus)}`)
    await page.keyboard.press('Enter')
    const pagesDialog = page.locator('#investor-pages-dialog')
    await pagesDialog.waitFor({ state: 'visible' })
    const pageDialogFocus = await pagesDialog.evaluate(dialog => {
      const style = getComputedStyle(document.activeElement)
      return { focusVisible: document.activeElement.matches(':focus-visible'), outline: style.outlineColor, width: style.outlineWidth, style: style.outlineStyle, surface: getComputedStyle(dialog).backgroundColor }
    })
    assert.equal(pageDialogFocus.focusVisible, true, `${width}px page switcher dialog should focus its current page with keyboard-visible focus`)
    assert.equal(pageDialogFocus.style, 'solid')
    assert.equal(pageDialogFocus.width, '3px')
    const pageDialogContrast = contrastRatio(pageDialogFocus.outline, pageDialogFocus.surface)
    assert.ok(pageDialogContrast >= 3, `${width}px page switcher dialog focus contrast should be at least 3:1: ${JSON.stringify(pageDialogFocus)} (${pageDialogContrast.toFixed(2)}:1)`)
    const closePageDialog = pagesDialog.getByRole('button', { name: 'Close Investor pages' })
    await closePageDialog.hover()
    const closeHover = await closePageDialog.evaluate(element => ({ foreground: getComputedStyle(element).color, background: getComputedStyle(element).backgroundColor }))
    const closeHoverContrast = contrastRatio(closeHover.foreground, closeHover.background)
    assert.ok(closeHoverContrast >= 3, `${width}px close icon hover contrast should be at least 3:1: ${JSON.stringify(closeHover)} (${closeHoverContrast.toFixed(2)}:1)`)
    console.log(`${width}px Investor page switcher: header mint ${headerContrast.toFixed(2)}:1, dialog focus ${pageDialogContrast.toFixed(2)}:1, close hover ${closeHoverContrast.toFixed(2)}:1`)
    await page.keyboard.press('Escape')
    await pagesDialog.waitFor({ state: 'hidden' })
    assert.equal(await switcher.evaluate(element => document.activeElement === element), true, `${width}px closing page switcher should restore focus`)
  }

  for (const width of [390, 1440]) {
    await page.setViewportSize({ width, height: 900 })
    const manageOrder = page.getByRole('button', { name: 'Manage order 101' })
    await manageOrder.focus()
    await page.keyboard.press('Enter')
    await page.getByRole('heading', { name: 'Manage order #101' }).waitFor()
    const reviewCancellation = page.getByRole('button', { name: 'Review cancellation' })
    await reviewCancellation.focus()
    await page.keyboard.press('Enter')
    await page.getByRole('heading', { name: 'Confirm cancellation' }).waitFor()
    const cancelDialog = page.locator('.task-dialog')
    const cancelDialogFocus = await cancelDialog.evaluate(dialog => {
      const style = getComputedStyle(document.activeElement)
      return { focusVisible: document.activeElement.matches(':focus-visible'), outline: style.outlineColor, width: style.outlineWidth, style: style.outlineStyle, surface: getComputedStyle(dialog).backgroundColor }
    })
    assert.equal(cancelDialogFocus.focusVisible, true, `${width}px cancellation dialog should focus its keyboard return action`)
    assert.equal(cancelDialogFocus.style, 'solid')
    assert.equal(cancelDialogFocus.width, '3px')
    const cancelDialogContrast = contrastRatio(cancelDialogFocus.outline, cancelDialogFocus.surface)
    assert.ok(cancelDialogContrast >= 3, `${width}px cancellation dialog focus contrast should be at least 3:1: ${JSON.stringify(cancelDialogFocus)} (${cancelDialogContrast.toFixed(2)}:1)`)
    const cancelClose = cancelDialog.getByRole('button', { name: 'Close Confirm cancellation' })
    await cancelClose.hover()
    const cancelCloseHover = await cancelClose.evaluate(element => ({ foreground: getComputedStyle(element).color, background: getComputedStyle(element).backgroundColor }))
    const cancelCloseContrast = contrastRatio(cancelCloseHover.foreground, cancelCloseHover.background)
    assert.ok(cancelCloseContrast >= 3, `${width}px cancellation close hover contrast should be at least 3:1: ${JSON.stringify(cancelCloseHover)} (${cancelCloseContrast.toFixed(2)}:1)`)
    console.log(`${width}px Orders cancellation: dialog focus ${cancelDialogContrast.toFixed(2)}:1, close hover ${cancelCloseContrast.toFixed(2)}:1`)
    await page.keyboard.press('Escape')
    await cancelDialog.waitFor({ state: 'hidden' })
    assert.equal(await manageOrder.evaluate(element => document.activeElement === element), true, `${width}px closing cancellation review should restore Manage focus`)
  }
  assert.equal(await page.evaluate(() => window.__taskDeskFixture.cancelCount), 0, 'contrast checks must not cancel fixture orders')
  await page.setViewportSize({ width: 1440, height: 900 })
  console.log('Investor dialogs: page switcher and cancellation have keyboard-visible 3:1+ focus at mobile/compact desktop; dark header retains mint focus and close hover is legible')
  const ordersType = await page.evaluate(() => ({
    section: getComputedStyle(document.querySelector('.task-orders-card h2')).fontSize,
    column: getComputedStyle(document.querySelector('.task-orders-card .th')).fontSize,
    headerColor: getComputedStyle(document.querySelector('.task-orders-card .th')).color,
  }))
  assert.equal(ordersType.section, '18px', 'Orders section title should recover the reference hierarchy')
  assert.equal(ordersType.column, '14px', 'Orders table labels should be readable and distinct')
  assert.equal(ordersType.headerColor, 'rgb(54, 82, 78)')
  const numericColumnAlignment = await page.locator('.task-orders-card table').evaluateAll(tables => tables.flatMap(table => {
    const headers = [...table.querySelectorAll('thead th.text-right')]
    const values = table.querySelector('tbody tr')?.children
    return headers.map(header => {
      const index = [...header.parentElement.children].indexOf(header)
      return { label: header.innerText.trim(), header: getComputedStyle(header).textAlign, value: getComputedStyle(values[index]).textAlign }
    })
  }))
  assert.ok(numericColumnAlignment.length >= 8, 'active, history and execution tables should expose their right-aligned numeric columns')
  assert.ok(numericColumnAlignment.every(column => column.header === 'right' && column.value === 'right'), JSON.stringify(numericColumnAlignment))
  assert.ok(await page.getByRole('cell', { name: '7', exact: true }).count() >= 1, 'active Sell should show seven remaining shares')
  assert.ok(await page.getByRole('heading', { name: 'Order history' }).count() === 1)
  assert.ok(await page.getByRole('heading', { name: 'Executions' }).count() === 1)
  assert.ok(await page.getByText('#901', { exact: true }).count() > 0, 'execution ID should be visible')
  const duplicateNameExecution = page.locator('.task-orders-card table tr').filter({ hasText: '#903' })
  assert.equal(await duplicateNameExecution.getByRole('cell', { name: 'Bought', exact: true }).count(), 1, 'execution side should use the API side even when buyer and seller names match')
  await page.getByRole('button', { name: 'Manage order 101' }).click()
  await page.getByRole('heading', { name: 'Manage order #101' }).waitFor()
  await page.getByRole('button', { name: 'Review cancellation' }).click()
  await page.getByRole('heading', { name: 'Confirm cancellation' }).waitFor()
  assert.equal(await page.evaluate(() => window.__taskDeskFixture.cancelCount), 0, 'reviewing cancellation must not call the API')
  await page.getByRole('button', { name: 'Back to order' }).click()
  await page.getByRole('button', { name: 'Review cancellation' }).click()
  await page.getByRole('button', { name: 'Confirm cancellation', exact: true }).click()
  await page.getByRole('heading', { name: 'Active orders (1)' }).waitFor()
  assert.equal(await page.evaluate(() => window.__taskDeskFixture.cancelCount), 1, 'confirm should send one cancellation request')
  await page.getByRole('heading', { name: 'Order history' }).waitFor()
  assert.ok(await page.getByText('#101 · Sell Limit').count() > 0, 'partially filled cancellation should remain in order history')
  assert.ok(await page.getByText('#901', { exact: true }).count() > 0, 'execution history should remain separate after cancellation')
  await page.screenshot({ path: join(screenshotDir, 'orders-history-and-executions.png'), fullPage: true })
  console.log('Orders flow: active -> Manage -> review -> back (no write) -> confirm (one write); partial cancellation remains in history')

  for (const width of [320, 390]) {
    await page.setViewportSize({ width, height: 844 })
    const mobileOrders = await page.evaluate(() => {
      const inspect = selector => {
        const list = document.querySelector(selector)
        const rows = [...(list?.querySelectorAll('li') ?? [])].map(row => {
          const time = row.querySelector('time')
          const badge = row.querySelector('.task-orders-mobile-head > span')
          const manage = row.querySelector('button[aria-label^="Manage order"]')
          const rowRect = row.getBoundingClientRect()
          const timeRect = time?.getBoundingClientRect()
          const badgeRect = badge?.getBoundingClientRect()
          const manageRect = manage?.getBoundingClientRect()
          const overlapsBadge = !!(timeRect && badgeRect && timeRect.left < badgeRect.right && timeRect.right > badgeRect.left && timeRect.top < badgeRect.bottom && timeRect.bottom > badgeRect.top)
          return {
            text: row.innerText,
            timestamp: time?.textContent?.trim() ?? '',
            timestampDateTime: time?.getAttribute('datetime') ?? '',
            timestampWidth: time?.clientWidth ?? 0,
            timestampScrollWidth: time?.scrollWidth ?? Infinity,
            timestampInsideRow: !!(timeRect && timeRect.left >= rowRect.left && timeRect.right <= rowRect.right),
            manageInsideRow: !!(manage && manageRect && manageRect.left >= rowRect.left && manageRect.right <= rowRect.right),
            overlapsBadge,
            rowWidth: rowRect.width,
            rowRight: rowRect.right,
          }
        })
        return {
          display: list ? getComputedStyle(list).display : 'missing',
          rows,
        }
      }
      return {
        active: inspect('.task-orders-mobile:not(.task-orders-history-mobile)'),
        activeTable: getComputedStyle(document.querySelector('.task-orders-desktop')).display,
        history: inspect('.task-orders-history-mobile'),
        historyTable: getComputedStyle(document.querySelector('.task-orders-history-desktop')).display,
        pageWidth: document.documentElement.scrollWidth,
        viewportWidth: innerWidth,
      }
    })
    assert.equal(mobileOrders.active.display, 'grid', `${width}px should show the active-order cards`)
    assert.equal(mobileOrders.activeTable, 'none', `${width}px should hide the active-order table`)
    assert.equal(mobileOrders.history.display, 'grid', `${width}px should show the order-history cards`)
    assert.equal(mobileOrders.historyTable, 'none', `${width}px should hide the order-history table`)
    assert.ok(mobileOrders.active.rows.length > 0 && mobileOrders.history.rows.length > 0, `${width}px active and history cards should both have rows`)
    assert.match(mobileOrders.active.rows[0].text, /TST/)
    assert.match(mobileOrders.active.rows[0].text, /Remaining\s+6 shares/)
    assert.match(mobileOrders.active.rows[0].text, /Open/)
    assert.match(mobileOrders.history.rows[0].text, /TST/)
    assert.match(mobileOrders.history.rows[0].text, /Cancelled/)
    assert.match(mobileOrders.history.rows[0].text, /Filled\s+3 shares/)
    assert.match(mobileOrders.history.rows[0].text, /Not filled\s+7 shares/)
    const timestamps = [...mobileOrders.active.rows, ...mobileOrders.history.rows]
    assert.ok(timestamps.every(row => row.timestamp.startsWith('Placed ') && row.timestampDateTime === '2026-12-24T05:30:00Z'), `${width}px active/history timestamps should retain their placement date: ${JSON.stringify(timestamps)}`)
    assert.ok(timestamps.every(row => row.timestampWidth > 0 && row.timestampScrollWidth <= row.timestampWidth + 1), `${width}px timestamps should not clip or overflow their text box: ${JSON.stringify(timestamps)}`)
    assert.ok(timestamps.every(row => row.timestampInsideRow && !row.overlapsBadge), `${width}px timestamps should fit inside their card and stay clear of status badges: ${JSON.stringify(timestamps)}`)
    assert.ok(mobileOrders.active.rows.every(row => row.manageInsideRow), `${width}px Manage controls should remain in the active card row`)
    assert.ok(timestamps.every(row => row.rowWidth <= mobileOrders.viewportWidth - 24), `${width}px order cards should fit the shared content gutter`)
    assert.ok(timestamps.every(row => row.rowRight <= mobileOrders.viewportWidth - 12), `${width}px order cards should fit the shared gutter`)
    assert.ok(mobileOrders.pageWidth <= mobileOrders.viewportWidth, `${width}px Orders should not overflow horizontally`)
    await page.screenshot({ path: join(screenshotDir, `orders-mobile-${width}-active-history.png`), fullPage: true })
    console.log(`${width}px Orders: active/history timestamps fit card width without text overflow, badge overlap or page overflow`)
  }
  await page.setViewportSize({ width: 700, height: 900 })
  const narrowTabletHistory = await page.evaluate(() => ({
    cards: getComputedStyle(document.querySelector('.task-orders-history-mobile')).display,
    table: getComputedStyle(document.querySelector('.task-orders-history-desktop')).display,
  }))
  assert.equal(narrowTabletHistory.cards, 'grid', 'history cards remain visible until the desktop table breakpoint')
  assert.equal(narrowTabletHistory.table, 'none', 'history table must not duplicate cards between 640px and 767px')
  await page.screenshot({ path: join(screenshotDir, 'orders-history-700px-breakpoint.png'), fullPage: true })
  await page.setViewportSize({ width: 768, height: 900 })
  const desktopHistoryBreakpoint = await page.evaluate(() => ({
    cards: getComputedStyle(document.querySelector('.task-orders-history-mobile')).display,
    table: getComputedStyle(document.querySelector('.task-orders-history-desktop')).display,
  }))
  assert.equal(desktopHistoryBreakpoint.cards, 'none', 'history cards hide at the desktop table breakpoint')
  assert.equal(desktopHistoryBreakpoint.table, 'block', 'history desktop table appears at the desktop table breakpoint')

  await page.goto(`${baseUrl}/investor/market`, { waitUntil: 'networkidle' })
  await page.setViewportSize({ width: 1024, height: 900 })
  const tablet = await page.evaluate(() => {
    const rect = selector => document.querySelector(selector).getBoundingClientRect()
    return { chart: rect('.mt-chart-host'), book: rect('.mt-book'), ticket: rect('.mt-ticket'), gutter: getComputedStyle(document.querySelector('main.app-main')).paddingInlineStart }
  })
  assert.ok(tablet.chart.y < tablet.book.y, 'tablet chart should stack before the order book')
  assert.ok(Math.abs(tablet.book.y - tablet.ticket.y) <= 1, 'tablet book and ticket should share the second row')
  assert.equal(tablet.gutter, '16px')
  console.log(`1024px layout: chart first at y=${Math.round(tablet.chart.y)}, depth/ticket next at y=${Math.round(tablet.book.y)}`)
  await page.setViewportSize({ width: 390, height: 844 })
  const mobile = await page.evaluate(() => {
    const main = document.querySelector('main.app-main')
    return {
      gutter: getComputedStyle(main).paddingInlineStart,
      chartFirst: document.querySelector('.mt-chart-host').compareDocumentPosition(document.querySelector('.mt-book')) & Node.DOCUMENT_POSITION_FOLLOWING,
      pageWidth: document.documentElement.scrollWidth,
      viewportWidth: innerWidth,
    }
  })
  assert.equal(mobile.gutter, '12px', 'mobile content gutter should be 12px')
  assert.ok(mobile.chartFirst, 'mobile DOM should keep the chart before book depth')
  assert.ok(mobile.pageWidth <= mobile.viewportWidth, 'mobile should not have horizontal page overflow')
  await page.getByRole('button', { name: 'Show depth' }).click()
  await page.locator('.mt-depth').waitFor({ state: 'visible' })
  const mobileBookSides = await page.evaluate(() => {
    const inspect = side => {
      const section = document.querySelector(`.mt-depth-side.mt-${side}`)
      const scroll = section?.querySelector('.mt-level-scroll')
      const best = section?.querySelector('.mt-level-best')
      const bounds = section?.getBoundingClientRect()
      const quote = best?.getBoundingClientRect()
      return {
        title: section?.querySelector('h3')?.innerText.trim(),
        overflowY: scroll ? getComputedStyle(scroll).overflowY : 'missing',
        scrollHeight: scroll?.scrollHeight ?? 0,
        clientHeight: scroll?.clientHeight ?? 0,
        label: best?.getAttribute('aria-label') ?? '',
        visible: !!(bounds && quote && quote.top >= bounds.top && quote.bottom <= bounds.bottom),
      }
    }
    return { asks: inspect('asks'), bids: inspect('bids') }
  })
  assert.equal(mobileBookSides.asks.title, 'Asks')
  assert.equal(mobileBookSides.bids.title, 'Bids')
  assert.ok(mobileBookSides.asks.scrollHeight > mobileBookSides.asks.clientHeight)
  assert.ok(mobileBookSides.bids.scrollHeight > mobileBookSides.bids.clientHeight)
  assert.ok(mobileBookSides.asks.visible && mobileBookSides.bids.visible, `mobile depth should keep both best quotes visible: ${JSON.stringify(mobileBookSides)}`)
  for (const [label, expectedLabel] of [['asks', 'Ask quote levels'], ['bids', 'Bid quote levels']]) {
    const side = page.locator(`.mt-depth-side.mt-${label} .mt-level-scroll`)
    assert.equal(await side.getAttribute('role'), 'region', `${expectedLabel} should be a named keyboard region`)
    assert.equal(await side.getAttribute('aria-label'), expectedLabel)
    assert.equal(await side.getAttribute('tabindex'), '0')
    await side.focus()
    const beforeKeys = await side.evaluate(element => ({
      scrollTop: element.scrollTop,
      scrollHeight: element.scrollHeight,
      clientHeight: element.clientHeight,
      overflowY: getComputedStyle(element).overflowY,
      focusTag: document.activeElement.tagName,
      focusLabel: document.activeElement.getAttribute('aria-label'),
      focused: document.activeElement === element,
      rect: { width: element.getBoundingClientRect().width, height: element.getBoundingClientRect().height },
    }))
    assert.equal(beforeKeys.focused, true, `${expectedLabel} should receive keyboard focus`)
    assert.equal(beforeKeys.focusLabel, expectedLabel)
    assert.equal(beforeKeys.overflowY, 'auto')
    assert.ok(beforeKeys.scrollHeight > beforeKeys.clientHeight, `${expectedLabel} needs real overflow before keyboard testing: ${JSON.stringify(beforeKeys)}`)
    await page.keyboard.press('Home')
    const afterHome = await side.evaluate(element => element.scrollTop)
    await page.keyboard.press('PageDown')
    const afterPageDown = await side.evaluate(element => ({ scrollTop: element.scrollTop, focused: document.activeElement === element }))
    await page.keyboard.press('End')
    const afterEnd = await side.evaluate(element => ({
      scrollTop: element.scrollTop,
      maxScrollTop: element.scrollHeight - element.clientHeight,
      scrollHeight: element.scrollHeight,
      clientHeight: element.clientHeight,
      overflowY: getComputedStyle(element).overflowY,
      focusTag: document.activeElement.tagName,
      focusLabel: document.activeElement.getAttribute('aria-label'),
      focused: document.activeElement === element,
      rect: { width: element.getBoundingClientRect().width, height: element.getBoundingClientRect().height },
    }))
    assert.equal(afterHome, 0, `${expectedLabel} Home should return to the start`)
    assert.ok(afterPageDown.scrollTop > 0 && afterPageDown.focused, `${expectedLabel} PageDown should scroll its focused region: ${JSON.stringify({ beforeKeys, afterPageDown })}`)
    assert.ok(afterEnd.scrollTop > 0 && Math.abs(afterEnd.maxScrollTop - afterEnd.scrollTop) <= 1, `${expectedLabel} End should reach the bottom of its own overflow: ${JSON.stringify({ beforeKeys, afterEnd })}`)
    assert.equal(afterEnd.focused, true, `${expectedLabel} should retain focus while scrolling`)
    assert.equal(afterEnd.focusLabel, expectedLabel)
    console.log(`${expectedLabel} keyboard scroll: ${JSON.stringify({ beforeKeys, afterHome, afterPageDown, afterEnd })}`)
  }
  console.log(`390px open depth: named ask/bid regions focus and scroll independently by keyboard`)
  for (const width of [390, 700]) {
    await page.setViewportSize({ width, height: 900 })
    const marketAction = await page.evaluate(() => {
      const list = document.querySelector('.mt-open-orders-mobile')
      const row = list?.querySelector('li')
      const action = row?.querySelector('button')
      const bounds = row?.getBoundingClientRect()
      const actionBounds = action?.getBoundingClientRect()
      return {
        display: list ? getComputedStyle(list).display : 'missing',
        text: row?.innerText ?? '',
        actionInsideRow: !!(bounds && actionBounds && actionBounds.left >= bounds.left && actionBounds.right <= bounds.right),
        actionVisible: !!(action && actionBounds && actionBounds.width > 0 && actionBounds.height > 0 && getComputedStyle(action).display !== 'none' && getComputedStyle(action).visibility === 'visible'),
        pageWidth: document.documentElement.scrollWidth,
      }
    })
    assert.equal(marketAction.display, 'grid', `${width}px Market should show compact open-order cards`)
    assert.match(marketAction.text, /TST/)
    assert.match(marketAction.text, /Cancel/)
    assert.ok(marketAction.actionInsideRow && marketAction.actionVisible, `${width}px Market Cancel should be visible alongside order identity: ${JSON.stringify(marketAction)}`)
    assert.ok(marketAction.pageWidth <= width, `${width}px Market should not overflow horizontally`)
    const cancelButton = page.locator('.mt-open-orders-mobile').getByRole('button', { name: 'Cancel order 101' })
    await cancelButton.focus()
    assert.equal(await cancelButton.evaluate(element => document.activeElement === element), true, `${width}px Market Cancel should be keyboard focusable`)
    await page.keyboard.press('Enter')
    await page.getByRole('heading', { name: 'Cancel open order?' }).waitFor()
    assert.equal(await page.evaluate(() => window.__taskDeskFixture.cancelCount), 0, `${width}px keyboard activation should review cancellation without writing`)
    await page.keyboard.press('Escape')
    await page.getByRole('heading', { name: 'Cancel open order?' }).waitFor({ state: 'hidden' })
    assert.equal(await cancelButton.evaluate(element => document.activeElement === element), true, `${width}px closing review should restore focus to Cancel`)
    console.log(`${width}px Market: Cancel visible in card and activates review by keyboard without sending a cancellation`)
  }
  await page.setViewportSize({ width: 390, height: 844 })
  await page.getByRole('button', { name: 'Hide depth' }).click()
  await page.setViewportSize({ width: 861, height: 844 })
  const orderBookRegion = page.getByRole('region', { name: 'Order book levels' })
  await orderBookRegion.focus()
  assert.equal(await orderBookRegion.evaluate(element => document.activeElement === element), true, 'desktop book region should receive focus before the breakpoint')
  await page.setViewportSize({ width: 860, height: 844 })
  const showDepth = page.getByRole('button', { name: 'Show depth' })
  await showDepth.waitFor({ state: 'visible' })
  assert.equal(await showDepth.evaluate(element => document.activeElement === element), true, 'focused book should move focus to visible Show depth when collapsing at 860px')
  assert.equal(await showDepth.getAttribute('aria-expanded'), 'false', 'focus recovery must not open depth')
  assert.equal(await page.locator('dialog[open]').count(), 0, 'book focus recovery must not open a ticket sheet')
  await page.setViewportSize({ width: 861, height: 844 })
  assert.equal(await orderBookRegion.evaluate(element => document.activeElement === element), true, 'book focus should return to the visible book region at 861px')

  const bestAsk = page.getByRole('button', { name: 'Set limit price to 12.51, ask, 2 shares' })
  await bestAsk.focus()
  await page.keyboard.press('Enter')
  const desktopLimitPrice = page.getByRole('spinbutton', { name: 'Limit price' })
  assert.equal(await desktopLimitPrice.inputValue(), '12.51', 'Enter on best ask should preserve its selected price draft')
  await page.setViewportSize({ width: 860, height: 844 })
  await showDepth.waitFor({ state: 'visible' })
  assert.equal(await showDepth.evaluate(element => document.activeElement === element), true, 'focused best ask should move focus to visible Show depth at 860px')
  assert.equal(await showDepth.getAttribute('aria-expanded'), 'false', 'best-ask focus recovery must not expand the depth sheet')
  assert.equal(await page.locator('dialog[open]').count(), 0, 'best-ask focus recovery must not open a ticket sheet')
  await page.setViewportSize({ width: 861, height: 844 })
  assert.equal(await bestAsk.evaluate(element => document.activeElement === element), true, 'best-ask focus should return to the visible quote at 861px')
  assert.equal(await desktopLimitPrice.inputValue(), '12.51', 'responsive focus recovery must preserve the price draft')
  await page.setViewportSize({ width: 390, height: 844 })

  const mobileSellAction = page.locator('.mt-dock').getByRole('button', { name: 'Sell', exact: true })
  await mobileSellAction.focus()
  assert.equal(await mobileSellAction.evaluate(element => document.activeElement === element), true, 'mobile Sell action should receive focus before the breakpoint')
  assert.equal(await page.locator('.mt-dock .mt-action').count(), 2, 'mobile should expose exactly the dock Buy/Sell actions')
  assert.equal(await page.locator('.mt-ticket .mt-sides button').count(), 0, 'desktop side controls should not create mobile tab stops')

  await page.setViewportSize({ width: 861, height: 844 })
  const desktopSellAction = page.locator('.mt-ticket .mt-sides').getByRole('button', { name: 'Sell', exact: true })
  await desktopSellAction.waitFor({ state: 'visible' })
  assert.equal(await desktopSellAction.evaluate(element => document.activeElement === element), true, 'Sell focus should follow the equivalent action at 861px')
  assert.equal(await page.locator('.mt-dock .mt-action').count(), 0, 'desktop should not retain hidden mobile tab stops')
  assert.equal(await page.locator('.mt-ticket .mt-sides button').count(), 2, 'desktop should expose exactly the ticket Buy/Sell controls')

  const quote = page.locator('.mt-level').first()
  await quote.focus()
  const quoteFocus = await quote.evaluate(element => {
    const style = getComputedStyle(element)
    return { outlineColor: style.outlineColor, outlineWidth: style.outlineWidth }
  })
  assert.deepEqual(quoteFocus, { outlineColor: 'rgb(16, 85, 90)', outlineWidth: '2px' }, 'quote rows should retain the teal focus ring')

  await desktopSellAction.focus()
  assert.equal(await desktopSellAction.evaluate(element => document.activeElement === element), true, 'desktop Sell should be focused before resizing back')
  await page.setViewportSize({ width: 860, height: 844 })
  await mobileSellAction.waitFor({ state: 'visible' })
  assert.equal(await mobileSellAction.evaluate(element => document.activeElement === element), true, 'Sell focus should follow the equivalent action at 860px')
  assert.equal(await page.locator('.mt-ticket .mt-sides button').count(), 0, 'mobile should not retain hidden desktop tab stops')

  await page.setViewportSize({ width: 861, height: 844 })
  await page.getByRole('button', { name: 'Set limit price to 12.51, ask, 2 shares' }).click()
  const desktopBuyAction = page.locator('.mt-ticket .mt-sides').getByRole('button', { name: 'Buy', exact: true })
  await desktopBuyAction.focus()
  await page.setViewportSize({ width: 860, height: 844 })
  assert.equal(await page.locator('dialog[open]').count(), 0, 'selecting a desktop quote must not open the mobile ticket sheet at 860px')
  const mobileBuyAction = page.locator('.mt-dock').getByRole('button', { name: 'Buy', exact: true })
  await mobileBuyAction.waitFor({ state: 'visible' })
  assert.equal(await mobileBuyAction.evaluate(element => document.activeElement === element), true, 'focused Buy should follow the 861px → 860px reflow')
  assert.ok(await mobileBuyAction.evaluate(element => { const rect = element.getBoundingClientRect(); const style = getComputedStyle(element); return rect.width > 0 && rect.height > 0 && style.display !== 'none' && style.visibility === 'visible' }), 'restored mobile Buy focus must be visible')
  assert.equal(await page.locator('[data-ticket-side-action]').count(), 2, 'mobile should expose only one Buy/Sell tab-stop pair')
  assert.equal(await page.locator('.mt-ticket .mt-sides button').count(), 0, 'desktop ticket controls must not remain as hidden mobile tab stops')

  await mobileBuyAction.click()
  const explicitBuySheet = page.locator('dialog[open]')
  await explicitBuySheet.waitFor({ state: 'visible' })
  assert.equal(await explicitBuySheet.getByRole('spinbutton', { name: 'Limit price' }).inputValue(), '12.51', 'quote draft should survive reflow until explicit sheet activation')
  await page.keyboard.press('Escape')
  await explicitBuySheet.waitFor({ state: 'hidden' })
  assert.equal(await mobileBuyAction.evaluate(element => document.activeElement === element), true, 'closing the ticket sheet should restore focus to its opener')

  await mobileSellAction.click()
  const reflowSheet = page.locator('dialog[open]')
  await reflowSheet.waitFor({ state: 'visible' })
  const reflowDialogSell = reflowSheet.locator('.mt-sides').getByRole('button', { name: 'Sell', exact: true })
  await reflowDialogSell.focus()
  await page.setViewportSize({ width: 859, height: 844 })
  assert.equal(await reflowDialogSell.evaluate(element => document.activeElement === element), true, 'dialog focus should stay inside the sheet during a mobile-only resize')
  await page.setViewportSize({ width: 861, height: 844 })
  await reflowSheet.waitFor({ state: 'hidden' })
  assert.equal(await desktopSellAction.evaluate(element => document.activeElement === element), true, 'dismissing the mobile Sell sheet at 861px should focus visible desktop Sell')
  assert.ok(await desktopSellAction.evaluate(element => { const rect = element.getBoundingClientRect(); const style = getComputedStyle(element); return rect.width > 0 && rect.height > 0 && style.display !== 'none' && style.visibility === 'visible' }), 'restored desktop Sell focus must not target a hidden control')
  assert.equal(await page.locator('.mt-dock .mt-action').count(), 0, 'desktop should not retain hidden mobile tab stops after sheet dismissal')
  assert.equal(await page.locator('[data-ticket-side-action]').count(), 2, 'desktop should expose only one Buy/Sell tab-stop pair after sheet dismissal')
  await page.setViewportSize({ width: 860, height: 844 })
  assert.equal(await page.locator('dialog[open]').count(), 0, 'a dismissed Sell sheet must not reopen when returning to 860px')
  assert.equal(await mobileSellAction.evaluate(element => document.activeElement === element), true, 'desktop Sell focus should follow the equivalent action on the return to 860px')
  assert.ok(await mobileSellAction.evaluate(element => { const rect = element.getBoundingClientRect(); const style = getComputedStyle(element); return rect.width > 0 && rect.height > 0 && style.display !== 'none' && style.visibility === 'visible' }), 'restored mobile Sell focus must not target a hidden control')
  assert.equal(await page.locator('[data-ticket-side-action]').count(), 2, 'mobile should not gain duplicate Buy/Sell tab stops after returning to 860px')

  await mobileSellAction.click()
  const reviewBreakpointDialog = page.locator('dialog[open]')
  await reviewBreakpointDialog.waitFor({ state: 'visible' })
  await reviewBreakpointDialog.getByRole('button', { name: 'Review sell order →' }).click()
  await page.getByRole('heading', { name: 'Review order' }).waitFor()
  await page.setViewportSize({ width: 861, height: 844 })
  assert.equal(await reviewBreakpointDialog.isVisible(), true, 'order review should remain modal when crossing to desktop')
  assert.equal(await page.evaluate(() => document.activeElement?.closest('dialog[open]') !== null), true, 'review dialog should retain focus while resizing to desktop')
  await page.keyboard.press('Escape')
  await reviewBreakpointDialog.waitFor({ state: 'hidden' })
  assert.equal(await desktopSellAction.evaluate(element => document.activeElement === element), true, 'closing a mobile-origin review on desktop should restore focus to visible Sell')
  await page.setViewportSize({ width: 860, height: 844 })
  assert.equal(await page.locator('dialog[open]').count(), 0, 'closing a responsive review must not leave the ticket sheet armed to reopen')
  await page.setViewportSize({ width: 861, height: 844 })
  const desktopReviewButton = page.locator('.mt-ticket .mt-form').getByRole('button', { name: 'Review sell order →' })
  await desktopReviewButton.click()
  const desktopOriginReview = page.locator('dialog[open]')
  await desktopOriginReview.waitFor({ state: 'visible' })
  await page.setViewportSize({ width: 860, height: 844 })
  assert.equal(await desktopOriginReview.isVisible(), true, 'desktop-origin order review should remain modal when crossing to mobile')
  assert.equal(await page.evaluate(() => document.activeElement?.closest('dialog[open]') !== null), true, 'desktop-origin review should retain focus during mobile reflow')
  await page.keyboard.press('Escape')
  await desktopOriginReview.waitFor({ state: 'hidden' })
  assert.equal(await mobileSellAction.evaluate(element => document.activeElement === element), true, 'closing desktop-origin review on mobile should restore focus to visible Sell')

  await page.keyboard.press('Tab')
  for (const action of await page.locator('.mt-dock .mt-action').all()) {
    await action.focus()
    const style = await action.evaluate(element => {
      const button = getComputedStyle(element)
      return {
        label: element.innerText.trim(),
        fill: button.backgroundColor,
        outline: button.outlineColor,
        outlineStyle: button.outlineStyle,
        outlineWidth: button.outlineWidth,
        outlineOffset: button.outlineOffset,
        shadow: button.boxShadow.match(/rgba?\([^)]*\)/)?.[0] ?? null,
        dock: getComputedStyle(element.parentElement).backgroundColor,
      }
    })
    assert.equal(style.outline, 'rgb(255, 255, 255)', `${style.label} should have a white inner focus ring`)
    assert.equal(style.outlineStyle, 'solid')
    assert.equal(style.outlineWidth, '2px')
    assert.equal(style.outlineOffset, '-2px')
    assert.ok(style.shadow, `${style.label} should have a contrasting outer focus ring`)
    const innerContrast = contrastRatio(style.outline, style.fill)
    const outerContrast = contrastRatio(style.shadow, style.dock)
    assert.ok(innerContrast >= 3, `${style.label} inner focus ring contrast should be at least 3:1: ${JSON.stringify(style)}`)
    assert.ok(outerContrast >= 3, `${style.label} outer focus ring contrast should be at least 3:1: ${JSON.stringify(style)}`)
    console.log(`${style.label} filled action focus contrast: inner ${innerContrast.toFixed(2)}:1, outer ${outerContrast.toFixed(2)}:1`)
    if (style.label === 'Sell') await page.screenshot({ path: join(screenshotDir, 'market-action-focus-contrast.png'), fullPage: true })
  }
  console.log('Market Buy/Sell focus: 860↔861px retains equivalent focus, only one responsive control set is tabbable, and both ring layers meet 3:1 contrast')

  await mobileSellAction.click()
  const ticketDialog = page.locator('dialog[open]')
  await ticketDialog.waitFor({ state: 'visible' })
  const dialogSell = ticketDialog.locator('.mt-sides').getByRole('button', { name: 'Sell', exact: true })
  await dialogSell.focus()
  await page.setViewportSize({ width: 859, height: 844 })
  assert.equal(await dialogSell.evaluate(element => document.activeElement === element), true, 'a modal control should keep focus when resizing within the mobile layout')
  await page.setViewportSize({ width: 861, height: 844 })
  await ticketDialog.waitFor({ state: 'hidden' })
  assert.equal(await desktopSellAction.evaluate(element => document.activeElement === element), true, 'closing the mobile modal at the breakpoint must restore focus to visible desktop Sell')
  console.log('Market ticket dialog focus remains modal-owned in mobile and returns to the equivalent visible desktop action')

  await page.setViewportSize({ width: 390, height: 844 })
  await page.getByRole('button', { name: 'Sell', exact: true }).last().click()
  await page.getByRole('heading', { name: 'Order ticket' }).waitFor()
  const mobileTicket = await page.locator('dialog[open]').innerText()
  assert.match(mobileTicket, /Shares owned\s+10 shares/)
  assert.match(mobileTicket, /Available shares\s+3 shares/)
  await page.locator('dialog[open] .mt-types').getByRole('button', { name: 'Market', exact: true }).click()
  await page.locator('dialog[open]').getByRole('button', { name: 'Increase quantity' }).click()
  await page.locator('dialog[open]').getByRole('button', { name: 'Review sell order →' }).click()
  await page.getByRole('heading', { name: 'Review order' }).waitFor()
  assert.equal(await page.evaluate(() => window.__taskDeskFixture.orderSubmissions.length), 0, 'reviewing the ticket must not submit an order')
  await page.getByRole('button', { name: 'Back to ticket' }).click()
  assert.equal(await page.locator('dialog[open] [aria-label="Quantity"]').inputValue(), '2', 'Back should preserve the edited quantity')
  assert.equal(await page.locator('dialog[open] .mt-types button[aria-pressed="true"]').innerText(), 'Market', 'Back should preserve the selected order type')
  await page.locator('dialog[open] .mt-form').getByRole('button', { name: 'Review sell order →' }).click()
  await page.getByRole('button', { name: 'Confirm sell order' }).click()
  await page.getByText('#105 TST · Filled. 2 of 2 filled.', { exact: true }).waitFor()
  const submittedTicket = await page.evaluate(() => window.__taskDeskFixture.orderSubmissions)
  assert.deepEqual(submittedTicket, [{ stockId: 1, side: 'Sell', type: 'Market', quantity: 2, limitPrice: 0 }], 'confirmed ticket should submit exactly one order with the chosen side/type/quantity')
  assert.equal(await page.locator('dialog[open]').count(), 0, 'confirming the normal ticket flow should close its dialog')
  await page.screenshot({ path: join(screenshotDir, 'market-mobile-ticket.png'), fullPage: true })
  const mobileBuyActionForPayload = page.locator('.mt-dock').getByRole('button', { name: 'Buy', exact: true })
  await mobileBuyActionForPayload.click()
  await page.getByRole('button', { name: 'Review buy order →' }).click()
  await page.getByRole('button', { name: 'Confirm buy order' }).click()
  await page.waitForFunction(() => window.__taskDeskFixture.orderSubmissions.length === 2)
  assert.deepEqual(await page.evaluate(() => window.__taskDeskFixture.orderSubmissions), [
    { stockId: 1, side: 'Sell', type: 'Market', quantity: 2, limitPrice: 0 },
    { stockId: 1, side: 'Buy', type: 'Market', quantity: 2, limitPrice: 0 },
  ], 'confirmed Buy ticket should submit exactly one Buy payload with the chosen type and quantity')
  console.log('390px layout: explicit ticket open, edit → review → back → confirm submits one Sell; Buy confirmation sends the matching Buy payload')

  await page.setViewportSize({ width: 1440, height: 900 })
  await page.goto(`${baseUrl}/investor/ipo`, { waitUntil: 'networkidle' })
  await page.getByRole('heading', { name: 'Offering index' }).waitFor()
  await page.getByRole('heading', { name: 'Fixture Solar' }).waitFor()
  assert.ok(await page.evaluate(() => window.__taskDeskFixture.calls.some(call => call.method === 'GET' && call.path === '/investor/ipos')), 'Offering index should load the explicit investor IPO fixture route')
  await page.getByRole('button', { name: /Upcoming/ }).click()
  await page.getByRole('heading', { name: 'Fixture Wind' }).waitFor()
  await page.getByRole('button', { name: /Allotted \/ Not allotted/ }).click()
  await page.getByRole('heading', { name: 'Fixture Geothermal' }).waitFor()
  await page.getByRole('button', { name: /Current IPOs/ }).click()
  await page.getByRole('link', { name: 'Apply for this IPO: Fixture Solar' }).click()
  await page.getByRole('heading', { name: 'Fixture Solar (FXS)' }).waitFor()
  await page.getByRole('heading', { name: 'Apply for this IPO' }).waitFor()
  assert.equal(await page.getByRole('spinbutton', { name: 'Shares you want' }).inputValue(), '100', 'open IPO fixture should expose its application form')
  await page.getByRole('link', { name: 'Back to IPOs' }).click()
  await page.getByRole('heading', { name: 'Offering index' }).waitFor()
  const ipoHead = await page.locator('.ipo-head').evaluate(element => ({ x: element.getBoundingClientRect().x, width: element.getBoundingClientRect().width }))
  assert.equal(ipoHead.x, 16, 'IPO heading should align with the shared desktop gutter')
  assert.ok(ipoHead.width >= 1400, 'IPO outer heading should use the available desktop rail')
  await page.screenshot({ path: join(screenshotDir, 'ipo-desktop-gutter.png'), fullPage: true })
  console.log(`1440px IPO: outer heading starts x=${Math.round(ipoHead.x)}, width ${Math.round(ipoHead.width)}px; current/upcoming/result fixtures and Apply route loaded`)

  await page.goto(`${baseUrl}/investor`, { waitUntil: 'networkidle' })
  await page.getByText('Total worth', { exact: true }).waitFor()
  const dashboardStats = await page.evaluate(() => {
    const row = document.querySelector('main.app-main > div.grid')
    const tiles = [...row.children].map(element => element.getBoundingClientRect().width)
    return { columns: getComputedStyle(row).gridTemplateColumns.split(' ').length, tiles }
  })
  assert.equal(dashboardStats.columns, 5, 'dashboard should give total worth two columns and three supporting metrics')
  assert.ok(dashboardStats.tiles[0] > dashboardStats.tiles[1] * 1.7, 'total worth should be visibly featured')
  await page.screenshot({ path: join(screenshotDir, 'dashboard-total-worth.png'), fullPage: true })
  console.log(`1440px Dashboard: ${dashboardStats.columns} columns; total-worth tile ${Math.round(dashboardStats.tiles[0])}px vs ${Math.round(dashboardStats.tiles[1])}px`)
  await page.setViewportSize({ width: 390, height: 844 })
  const mobileDashboardHoldings = await page.evaluate(() => {
    const card = [...document.querySelectorAll('main.app-main section.card')].find(section => section.querySelector('h2')?.textContent.includes('Your holdings'))
    const list = card?.querySelector('.dashboard-holdings-mobile')
    const desktop = card?.querySelector('.hidden.overflow-x-auto')
    return {
      listDisplay: list ? getComputedStyle(list).display : 'missing',
      tableDisplay: desktop ? getComputedStyle(desktop).display : 'missing',
      rowText: list?.querySelector('li')?.innerText ?? '',
      pageWidth: document.documentElement.scrollWidth,
      viewportWidth: innerWidth,
    }
  })
  assert.equal(mobileDashboardHoldings.listDisplay, 'grid', 'mobile Dashboard should show compact holding rows')
  assert.equal(mobileDashboardHoldings.tableDisplay, 'none', 'mobile Dashboard should hide the wide holdings table')
  assert.match(mobileDashboardHoldings.rowText, /TST/)
  assert.match(mobileDashboardHoldings.rowText, /10 shares/)
  assert.match(mobileDashboardHoldings.rowText, /Value/)
  assert.match(mobileDashboardHoldings.rowText, /Profit \/ loss/)
  assert.ok(mobileDashboardHoldings.pageWidth <= mobileDashboardHoldings.viewportWidth, 'mobile Dashboard should not scroll sideways')
  await page.locator('.dashboard-holdings-mobile').getByText('Price details', { exact: true }).click()
  await page.locator('.dashboard-holdings-mobile').getByText('Avg buy', { exact: true }).waitFor()
  await page.locator('.dashboard-holdings-mobile').getByText('Now', { exact: true }).waitFor()
  await page.screenshot({ path: join(screenshotDir, 'dashboard-mobile-holdings.png'), fullPage: true })
  console.log('390px Dashboard holdings: symbol, shares, value and P/L visible; average/current prices in accessible details')
  await page.setViewportSize({ width: 1440, height: 900 })

  await page.goto(`${baseUrl}/investor/portfolio`, { waitUntil: 'networkidle' })
  await page.getByRole('heading', { name: 'Holdings' }).waitFor()
  const portfolioColumns = await page.locator('main.app-main > div.grid').evaluate(element => getComputedStyle(element).gridTemplateColumns.split(' ').length)
  assert.equal(portfolioColumns, 3, 'Portfolio should use three desktop metric columns')
  await page.setViewportSize({ width: 390, height: 844 })
  const portfolioMobile = await page.evaluate(() => {
    const row = document.querySelector('.portfolio-holding-mobile')
    const facts = row.querySelector('.portfolio-holding-facts').getBoundingClientRect()
    return {
      cardDisplay: getComputedStyle(document.querySelector('.portfolio-holdings-mobile')).display,
      tableDisplay: getComputedStyle(document.querySelector('main.app-main .hidden.overflow-x-auto')).display,
      hasPnl: row.innerText.includes('Profit / loss'),
      factsRight: facts.right,
      pageWidth: document.documentElement.scrollWidth,
      viewportWidth: innerWidth,
    }
  })
  assert.notEqual(portfolioMobile.cardDisplay, 'none', 'mobile should show labelled holding rows')
  assert.equal(portfolioMobile.tableDisplay, 'none', 'mobile should hide the wide holdings table')
  assert.ok(portfolioMobile.hasPnl, 'mobile holding row must keep its profit/loss visible')
  assert.ok(portfolioMobile.factsRight <= portfolioMobile.viewportWidth, 'mobile holding facts must fit without clipping')
  assert.ok(portfolioMobile.pageWidth <= portfolioMobile.viewportWidth, 'mobile Portfolio should not have page overflow')
  await page.screenshot({ path: join(screenshotDir, 'portfolio-mobile-holdings.png'), fullPage: true })
  console.log(`Portfolio: ${portfolioColumns} desktop metric columns; 390px mobile P/L row fits ${Math.round(portfolioMobile.factsRight)}px`)

  await page.goto(`${baseUrl}/investor/wallet`, { waitUntil: 'networkidle' })
  await page.getByRole('heading', { name: 'Recent deposits and payment attempts' }).waitFor()
  const walletMobile = await page.evaluate(() => {
    const attemptsCard = [...document.querySelectorAll('main.app-main h2')].find(element => element.textContent.includes('Recent deposits'))?.closest('section')
    const details = document.querySelector('.wallet-setup-help')
    return {
      warning: document.querySelector('.wallet-sandbox-warning')?.innerText,
      helpOpen: details.open,
      attemptsTop: attemptsCard.getBoundingClientRect().top + scrollY,
      pageWidth: document.documentElement.scrollWidth,
      viewportWidth: innerWidth,
    }
  })
  assert.match(walletMobile.warning, /Official eSewa ePay sandbox/)
  assert.equal(walletMobile.helpOpen, false, 'long sandbox setup help should be collapsed by default')
  assert.ok(walletMobile.attemptsTop < 680, `payment attempts should appear earlier on mobile, got y=${Math.round(walletMobile.attemptsTop)}`)
  assert.ok(walletMobile.pageWidth <= walletMobile.viewportWidth)
  await page.screenshot({ path: join(screenshotDir, 'wallet-mobile-attempts.png'), fullPage: true })
  console.log(`390px Wallet: attempts card y=${Math.round(walletMobile.attemptsTop)}px; setup help collapsed, sandbox warning visible`)

  await page.goto(`${baseUrl}/company?role=Company`, { waitUntil: 'networkidle' })
  await page.getByRole('heading', { name: 'Apply for an IPO' }).waitFor()
  const companyHeader = await page.evaluate(() => {
    const profile = document.querySelector('.workspace-profile').getBoundingClientRect()
    const trigger = document.querySelector('.workspace-menu-trigger').getBoundingClientRect()
    return { profileX: profile.x, profileRight: profile.right, profileWidth: profile.width, triggerRight: trigger.right, scrollWidth: document.documentElement.scrollWidth, viewportWidth: innerWidth }
  })
  assert.ok(companyHeader.profileX >= 0 && companyHeader.profileRight <= companyHeader.viewportWidth, 'company profile control should fit inside the mobile viewport')
  assert.ok(companyHeader.profileWidth >= 44, 'company profile should retain its 44px touch target')
  assert.ok(companyHeader.triggerRight <= companyHeader.profileX, 'current-page label should shrink before the profile control')
  assert.ok(companyHeader.scrollWidth <= companyHeader.viewportWidth, 'company screen should not overflow horizontally')
  await page.screenshot({ path: join(screenshotDir, 'company-mobile-header.png'), fullPage: true })
  console.log(`390px Company header: profile x=${Math.round(companyHeader.profileX)}, width=${Math.round(companyHeader.profileWidth)}, right=${Math.round(companyHeader.profileRight)}`)

  await page.setViewportSize({ width: 1440, height: 900 })
  await page.goto(`${baseUrl}/admin?role=Admin`, { waitUntil: 'networkidle' })
  await page.getByText('Traded value today', { exact: true }).waitFor()
  assert.equal(await page.getByRole('link', { name: 'Overview' }).getAttribute('aria-current'), 'page')
  await page.screenshot({ path: join(screenshotDir, 'admin-overview-fixture.png'), fullPage: true })
  await page.getByRole('link', { name: 'Users' }).click()
  await page.waitForURL('**/admin/users')
  await page.getByRole('heading', { name: 'All users' }).waitFor()
  await page.getByText('Fixture Investor', { exact: true }).waitFor()
  await page.screenshot({ path: join(screenshotDir, 'admin-users-fixture.png'), fullPage: true })
  await page.getByRole('button', { name: 'Open profile for Mina Rai' }).click()
  await page.getByRole('button', { name: 'Sign out', exact: true }).click()
  await page.getByRole('button', { name: 'Confirm sign out', exact: true }).click()
  await page.waitForURL('**/login')
  assert.equal(await page.evaluate(() => localStorage.getItem('stock_playground_token')), null, 'Admin sign out should clear the local fixture session')

  await page.goto(`${baseUrl}/officer?role=Officer`, { waitUntil: 'networkidle' })
  await page.getByRole('heading', { name: 'IPO applications' }).waitFor()
  await page.locator('.officer-ipo-desktop').getByText('Fixture Hydro', { exact: true }).waitFor()
  assert.equal(await page.getByRole('link', { name: 'IPO desk' }).getAttribute('aria-current'), 'page')
  for (const width of [390, 700]) {
    await page.setViewportSize({ width, height: 900 })
    const officerAction = await page.evaluate(() => {
      const list = document.querySelector('.officer-ipo-mobile')
      const row = list?.querySelector('li')
      const action = row?.querySelector('button')
      const bounds = row?.getBoundingClientRect()
      const actionBounds = action?.getBoundingClientRect()
      return {
        display: list ? getComputedStyle(list).display : 'missing',
        text: row?.innerText ?? '',
        actionInsideRow: !!(bounds && actionBounds && actionBounds.left >= bounds.left && actionBounds.right <= bounds.right),
        actionVisible: !!(action && actionBounds && actionBounds.width > 0 && actionBounds.height > 0 && getComputedStyle(action).display !== 'none' && getComputedStyle(action).visibility === 'visible'),
        pageWidth: document.documentElement.scrollWidth,
      }
    })
    assert.equal(officerAction.display, 'grid', `${width}px Officer should show compact IPO review cards`)
    assert.match(officerAction.text, /Fixture Hydro/)
    assert.match(officerAction.text, /FXH/)
    assert.match(officerAction.text, /Review/)
    assert.ok(officerAction.actionInsideRow && officerAction.actionVisible, `${width}px Officer Review should be visible alongside company identity: ${JSON.stringify(officerAction)}`)
    assert.ok(officerAction.pageWidth <= width, `${width}px Officer should not overflow horizontally`)
    const reviewButton = page.locator('.officer-ipo-mobile').getByRole('button', { name: 'Review', exact: true })
    await reviewButton.focus()
    assert.equal(await reviewButton.evaluate(element => document.activeElement === element), true, `${width}px Officer Review should be keyboard focusable`)
    await page.keyboard.press('Enter')
    const reviewHeading = page.getByRole('heading', { name: 'Review application - Fixture Hydro (FXH)' })
    await reviewHeading.waitFor()
    await page.getByRole('button', { name: 'Close panel' }).click()
    await reviewHeading.waitFor({ state: 'detached' })
    console.log(`${width}px Officer: Review visible in card and activates the application panel by keyboard`)
    await page.screenshot({ path: join(screenshotDir, `officer-ipo-mobile-${width}.png`), fullPage: true })
  }
  await page.setViewportSize({ width: 1440, height: 900 })
  await page.screenshot({ path: join(screenshotDir, 'officer-ipo-fixture.png'), fullPage: true })
  await page.getByRole('button', { name: 'Review', exact: true }).click()
  await page.getByRole('heading', { name: 'Review application - Fixture Hydro (FXH)' }).waitFor()
  await page.getByRole('button', { name: 'Close panel' }).click()
  await page.screenshot({ path: join(screenshotDir, 'officer-ipo-fixture.png'), fullPage: true })
  await page.getByRole('button', { name: 'Open profile for Mina Rai' }).click()
  await page.getByRole('button', { name: 'Sign out', exact: true }).click()
  await page.getByRole('button', { name: 'Confirm sign out', exact: true }).click()
  await page.waitForURL('**/login')
  assert.equal(await page.evaluate(() => localStorage.getItem('stock_playground_token')), null, 'Officer sign out should clear the local fixture session')

  await page.goto(`${baseUrl}/admin?role=Investor`, { waitUntil: 'networkidle' })
  await page.waitForURL('**/investor')
  await page.getByText('Total worth', { exact: true }).waitFor()
  assert.equal(new URL(page.url()).pathname, '/investor', 'an Investor visiting the Admin route should be redirected to their own workspace')
  console.log('Admin: overview -> Users navigation -> confirmed sign-out; Officer: IPO review and confirmed sign-out; Investor-to-Admin guard redirects to /investor')

  assert.deepEqual(errors, [], `browser console/page errors: ${errors.join(' | ')}`)
  console.log(`screenshots: ${screenshotDir}`)
} finally {
  if (browser) await browser.close()
  if (fixture && fixture.exitCode === null) {
    const stopped = new Promise(resolve => fixture.once('exit', resolve))
    fixture.kill('SIGTERM')
    await stopped
  }
}
