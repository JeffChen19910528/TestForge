import { expect, test } from '@playwright/test'
import { finishRun, register, stat } from './helpers'
import { example, screenshot, TestForge } from './server'

test.describe.configure({ mode: 'serial' })
const app = new TestForge(5392)
test.beforeEach(async ({ page }) => { await app.signIn(page) })
test.beforeAll(() => app.start())
test.afterAll(() => app.dispose())

test('execute API, integration and browser workflow tests', async ({ page }) => {
  await register(page, app.url, example('api-service'))
  await expect(page.getByText('7 of 7 tests')).toBeVisible()
  await page.screenshot({ path: screenshot('test-explorer') })
  await page.getByRole('button', { name: 'Run all' }).click()
  await finishRun(page, true)
  await expect(stat(page, 'Passed')).toHaveText('7')
  await expect(page.getByRole('cell', { name: 'add-item.testforge-workflow.json' }).first()).toBeVisible()
  await page.getByRole('tab', { name: 'Environment & artifacts' }).click()
  await expect(page.getByRole('button', { name: /final\.png/ })).toBeVisible()
})

test('execute an existing Playwright suite', async ({ page }) => {
  await register(page, app.url, example('playwright-web'))
  await page.getByRole('button', { name: 'Run all' }).click()
  await finishRun(page, true)
  await expect(stat(page, 'Passed')).toHaveText('1')
})

test('create an API suite in the editor and run it', async ({ page }) => {
  await page.goto(`${app.url}/projects`)
  await page.getByRole('link', { name: 'api-service' }).click()
  await page.getByRole('tab', { name: 'API tests' }).click()
  await page.getByRole('button', { name: 'New API suite' }).click()
  await page.getByLabel('Definition name').fill('editor suite')
  await page.getByRole('button', { name: 'Add request' }).click()
  await page.getByLabel('Base URL').fill('http://127.0.0.1:1')
  await page.screenshot({ path: screenshot('api-editor') })
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('cell', { name: 'editor suite' })).toBeVisible()
  await page.getByRole('tab', { name: 'Test explorer' }).click()
  await expect(page.getByText('8 of 8 tests')).toBeVisible()
  // Nothing listens on port 1, so this must be reported as infrastructure, not as a pass or a failed assertion.
  await page.getByRole('row', { name: /request 1/ }).getByRole('checkbox').check()
  await page.getByRole('button', { name: 'Run selected (1)' }).click()
  await finishRun(page)
  await expect(stat(page, 'Errors / timeouts')).toHaveText(/1 \/ 0|0 \/ 1/)
})
