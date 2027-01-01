import { expect, test } from '@playwright/test'
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { register, stat } from './helpers'
import { screenshot, TestForge } from './server'

test.describe.configure({ mode: 'serial' })
const app = new TestForge(5393)
const slow = mkdtempSync(join(tmpdir(), 'tf-slow-'))
test.beforeEach(async ({ page }) => { await app.signIn(page) })
test.beforeAll(async () => {
  writeFileSync(join(slow, 'test_slow.py'), 'import time, unittest\nclass T(unittest.TestCase):\n    def test_slow(self):\n        time.sleep(90)\n')
  await app.start()
})
test.afterAll(async () => {
  await app.dispose()
  rmSync(slow, { recursive: true, force: true })
})

test('cancel a running execution', async ({ page }) => {
  await register(page, app.url, slow)
  await page.getByRole('button', { name: 'Run all' }).click()
  await page.getByRole('button', { name: 'Trust and run' }).click()
  await expect(page.getByText(/--- unittest/)).toBeVisible()
  await page.getByRole('button', { name: 'Cancel execution' }).click()
  await expect(page.locator('.ant-typography, h3').getByText('Cancelled').first()).toBeVisible()
  await expect(stat(page, 'Passed')).toHaveText('0')
})

test('settings: environment profile and tool diagnostics', async ({ page }) => {
  await page.goto(`${app.url}/settings`)
  await page.getByRole('tab', { name: 'Environment profiles' }).click()
  await page.getByRole('button', { name: 'New profile' }).click()
  await page.getByLabel('Profile name').fill('staging')
  await page.getByLabel('Secrets').fill('API_TOKEN=super-secret-value')
  await page.getByRole('button', { name: 'Save profile' }).click()
  await page.getByRole('button', { name: 'Edit' }).click()
  await expect(page.getByLabel('Secrets')).toHaveValue('API_TOKEN=********')
  // Readiness first: the diagnostics launch real browsers, so wait for the answer itself and record how long it took.
  const started = Date.now()
  const answered = page.waitForResponse((r) => r.url().endsWith('/api/doctor?part=browsers'))
  await page.getByRole('tab', { name: 'Tools & frameworks' }).click()
  const doctor = await answered
  expect(doctor.status()).toBe(200)
  const slowest = ((await doctor.json()) as { name: string; durationMs: number }[]).sort((a, b) => b.durationMs - a.durationMs)[0]!
  console.log(`diagnostics answered in ${Date.now() - started} ms; slowest check: ${slowest.name} ${slowest.durationMs} ms`)
  await expect(page.getByRole('row', { name: /Browser: chromium/ })).toContainText('Available')
  await page.screenshot({ path: screenshot('doctor') })
})
