import { expect, test } from '@playwright/test'
import { readFileSync } from 'node:fs'
import { finishRun, register, stat } from './helpers'
import { example, screenshot, TestForge } from './server'

test.describe.configure({ mode: 'serial' })
const app = new TestForge(5391)
test.beforeEach(async ({ page }) => { await app.signIn(page) })
test.beforeAll(() => app.start())
test.afterAll(() => app.dispose())

test('first launch shows an empty overview', async ({ page }) => {
  await page.goto(app.url)
  await expect(page.getByText('No projects registered yet')).toBeVisible()
})

test('register, discover, and run unit tests', async ({ page }) => {
  await register(page, app.url, example('python-pytest'))
  await expect(page.getByText('6 of 6 tests')).toBeVisible()
  await page.getByRole('tab', { name: 'Discovery' }).click()
  await expect(page.getByRole('cell', { name: 'python -m pytest' })).toBeVisible()

  await page.getByRole('button', { name: 'Run category' }).hover()
  await page.getByRole('menuitem', { name: 'Unit tests' }).click()
  await finishRun(page, true)
  await expect(stat(page, 'Passed')).toHaveText('3')
  await expect(stat(page, 'Failed')).toHaveText('1')
  await expect(stat(page, 'Skipped')).toHaveText('1')

  // Result inspection: error and stack trace of the failing test.
  await page.getByRole('row', { name: /test_intentionally_failing_example/ }).getByRole('button', { name: 'Expand row' }).click()
  await expect(page.getByText('Stack trace')).toBeVisible()
  await expect(page.getByText(/assert 2\.0 == 3/).first()).toBeVisible()
  await page.screenshot({ path: screenshot('execution-results') })
})

test('run integration tests', async ({ page }) => {
  await page.goto(`${app.url}/projects`)
  await page.getByRole('link', { name: 'python-pytest' }).click()
  await page.getByRole('button', { name: 'Run category' }).hover()
  await page.getByRole('menuitem', { name: 'Integration tests' }).click()
  await finishRun(page)
  await expect(stat(page, 'Total')).toHaveText('1')
  await expect(stat(page, 'Passed')).toHaveText('1')
})

test('coverage, failures and report export', async ({ page }) => {
  await page.goto(`${app.url}/projects`)
  await page.getByRole('link', { name: 'python-pytest' }).click()
  await page.getByRole('button', { name: 'Run all' }).click()
  await finishRun(page)

  for (const format of ['HTML', 'JSON', 'XML', 'CSV']) {
    const download = page.waitForEvent('download')
    await page.getByRole('link', { name: format }).or(page.getByRole('button', { name: format })).click()
    const file = await (await download).path()
    expect(readFileSync(file, 'utf8')).toContain('test_intentionally_failing_example')
  }

  await page.goto(`${app.url}/coverage`)
  await expect(page.getByRole('cell', { name: 'shop.py' })).toBeVisible()
  await expect(stat(page, 'Line coverage')).toHaveText('100.0%')
  await page.screenshot({ path: screenshot('coverage'), fullPage: true })

  await page.goto(`${app.url}/failures`)
  await expect(page.getByText('Currently failing tests (1)')).toBeVisible()
  await page.screenshot({ path: screenshot('failures') })

  await page.goto(app.url)
  await expect(stat(page, 'Test cases')).toHaveText('6')
  await page.screenshot({ path: screenshot('overview') })
})

test('history persists across an application restart and runs can be compared', async ({ page }) => {
  await app.stop()
  await app.start()
  await page.goto(`${app.url}/history`)
  await expect(page.getByRole('row', { name: /python-pytest/ })).toHaveCount(3)
  const boxes = page.getByRole('row', { name: /python-pytest/ }).getByRole('checkbox')
  await boxes.nth(0).check()
  await boxes.nth(2).check()
  await page.getByRole('button', { name: 'Compare selected (2/2)' }).click()
  await expect(page.getByRole('dialog').getByText(/different test configuration/)).toBeVisible()
})
