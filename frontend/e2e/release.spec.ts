import { expect, test, type Page } from '@playwright/test'
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { finishRun, register, stat } from './helpers'
import { TestForge } from './server'

/** Behaviour of the packaged application: configuration, classification, workflows, regression, lifecycle and cleanup. */
test.describe.configure({ mode: 'serial' })
const app = new TestForge(5394)
const directories: string[] = []

// Spaces and non-ASCII characters are deliberate: paths like this must work on every platform.
function project(files: Record<string, string>) {
  const dir = mkdtempSync(join(tmpdir(), 'tf proj 測試-'))
  directories.push(dir)
  for (const [name, content] of Object.entries(files)) writeFileSync(join(dir, name), content)
  return dir
}

const unittest = (...bodies: [string, string][]) =>
  `import os, time, unittest\nclass T(unittest.TestCase):\n${bodies.map(([n, b]) => `    def ${n}(self):\n        ${b}\n`).join('')}`

const tab = (page: Page, name: string) => page.getByRole('tab', { name }).click()
const option = (page: Page, value: string) => page.locator(`.ant-select-dropdown:visible .ant-select-item-option[title="${value}"]`).click()
const alive = (pid: number) => {
  try { process.kill(pid, 0); return true } catch { return false }
}

test.beforeEach(async ({ page }) => { await app.signIn(page) })
test.beforeAll(async () => { await app.start() })
test.afterAll(async () => {
  await app.dispose()
  for (const d of directories) rmSync(d, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 })
})

test('project settings are saved, survive a restart and change how tests run', async ({ page }) => {
  await register(page, app.url, project({ 'test_cfg.py': unittest(['test_slow', 'time.sleep(8)'], ['test_fail', 'self.fail("boom")']) }))
  const url = page.url()
  await tab(page, 'Settings')
  await page.getByLabel('Project name').fill('configured project')
  await page.getByLabel('Timeout per target (seconds)').fill('3')
  await page.getByLabel('Retries for failed tests').fill('1')
  await page.getByLabel('Memory limit per process tree (MB)').fill('900')
  await page.getByLabel('Maximum failing tests').fill('0')
  await page.getByRole('button', { name: 'Save settings' }).click()
  await expect(page.getByText('Settings saved')).toBeVisible()

  await app.stop()
  await app.start()
  await page.goto(url)
  await tab(page, 'Settings')
  await expect(page.getByLabel('Project name')).toHaveValue('configured project')
  await expect(page.getByLabel('Timeout per target (seconds)')).toHaveValue('3')
  await expect(page.getByLabel('Retries for failed tests')).toHaveValue('1')
  await expect(page.getByLabel('Memory limit per process tree (MB)')).toHaveValue('900')

  // The 3 second limit must now stop the 8 second test.
  await page.getByRole('button', { name: 'Run all' }).click()
  await finishRun(page, true)
  // The test that had already finished keeps its result; only the unfinished one timed out.
  await expect(stat(page, 'Errors / timeouts')).toHaveText('0 / 1')

  await page.goto(url)
  await tab(page, 'Settings')
  await page.getByLabel('Timeout per target (seconds)').fill('60')
  await page.getByRole('button', { name: 'Save settings' }).click()
  await expect(page.getByText('Settings saved')).toBeVisible()
  await page.getByRole('button', { name: 'Run all' }).click()
  await finishRun(page)
  await expect(stat(page, 'Failed')).toHaveText('1')
  await expect(stat(page, 'Quality gate')).toHaveText('Failed')
  await tab(page, 'Log')
  await expect(page.getByText(/retry/i).first()).toBeVisible()
})

test('manual classification is kept across rescan and restart, automatic ones are recomputed', async ({ page }) => {
  await register(page, app.url, project({ 'test_kind.py': unittest(['test_one', 'pass'], ['test_two', 'pass']) }))
  const url = page.url()
  const row = (name: string) => page.getByRole('row', { name: new RegExp(name) })
  await expect(row('test_one')).toContainText('Unit')
  await row('test_one').locator('.ant-select').click()
  await option(page, 'E2E')
  await expect(row('test_one').locator('.ant-select')).toContainText('E2E')
  await page.getByRole('button', { name: 'Rescan' }).click()
  await expect(page.getByText('Rescanned')).toBeVisible()
  await expect(row('test_one').locator('.ant-select')).toContainText('E2E')
  await app.stop()
  await app.start()
  await page.goto(url)
  await expect(row('test_one').locator('.ant-select')).toContainText('E2E')
  await expect(row('test_one').locator('.ant-select')).toHaveAttribute('title', 'Set by: manual')
  await expect(row('test_two').locator('.ant-select')).toContainText('Unit')
  await expect(row('test_two').locator('.ant-select')).not.toHaveAttribute('title', 'Set by: manual')
})

test('workflow editor: add, edit, delete, save, reopen and run steps', async ({ page }) => {
  await register(page, app.url, project({ 'test_w.py': unittest(['test_ok', 'pass']) }))
  const url = page.url()
  const step = (n: number, field: string) => page.getByLabel(`Step ${n} ${field}`)
  await tab(page, 'Browser workflows')
  await page.getByRole('button', { name: 'New workflow' }).click()
  await page.getByLabel('Definition name').fill('dashboard title')
  // The template has goto, expectTitle and screenshot. TestForge's own page is the system under test.
  await step(1, 'url').fill(`${app.url}/`)
  await step(2, 'value').fill('TestForge')
  await page.getByRole('button', { name: 'Add step' }).click()
  await page.getByRole('button', { name: 'Add step' }).click()
  await page.locator('.ant-select').filter({ has: step(4, 'action') }).click()
  await option(page, 'expectVisible')
  await step(4, 'selector').fill('text=Sign in to TestForge')
  await page.getByRole('button', { name: 'Delete step 5' }).click()
  await expect(step(5, 'action')).toHaveCount(0)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByRole('cell', { name: 'dashboard title' })).toBeVisible()

  await page.goto(url)
  await tab(page, 'Browser workflows')
  await page.getByRole('button', { name: 'Edit' }).click()
  await expect(step(1, 'url')).toHaveValue(`${app.url}/`)
  await expect(step(4, 'selector')).toHaveValue('text=Sign in to TestForge')
  await page.getByRole('button', { name: 'Cancel' }).click()
  await page.getByRole('button', { name: 'Run all' }).click()
  await finishRun(page, true)
  await expect(stat(page, 'Passed')).toHaveText('2')

  await page.goto(url)
  await tab(page, 'Browser workflows')
  await page.getByRole('button', { name: 'Edit' }).click()
  await step(2, 'value').fill('a title this page does not have')
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await page.getByRole('button', { name: 'Run all' }).click()
  await finishRun(page)
  await expect(stat(page, 'Failed')).toHaveText('1')
})

test('regression: baseline, a change that breaks a test, and the quality gate', async ({ page }) => {
  const dir = project({ 'test_reg.py': unittest(['test_keep', 'pass'], ['test_break', 'pass']) })
  await register(page, app.url, dir)
  const url = page.url()
  await tab(page, 'Settings')
  await page.getByRole('switch', { name: 'No new failures' }).click()
  await page.getByRole('button', { name: 'Save settings' }).click()
  await expect(page.getByText('Settings saved')).toBeVisible()
  await page.getByRole('button', { name: 'Run all' }).click()
  await finishRun(page, true)
  await expect(stat(page, 'Passed')).toHaveText('2')

  writeFileSync(join(dir, 'test_reg.py'), unittest(['test_keep', 'pass'], ['test_break', 'self.assertEqual(1, 2)']))
  await page.goto(url)
  await page.getByRole('button', { name: 'Run regression' }).click()
  await finishRun(page)
  await expect(stat(page, 'Quality gate')).toHaveText('Failed')
  await tab(page, 'Regression')
  await expect(page.getByText('Newly failing (1)')).toBeVisible()
  await expect(page.getByRole('tabpanel').getByText(/test_break/).first()).toBeVisible()
  await expect(page.getByText('Baseline:')).toBeVisible()
})

test('lifecycle: cancel and shutdown leave no test process behind, history persists', async ({ page }) => {
  const dir = project({})
  const pidFile = join(dir, 'pid.txt')
  writeFileSync(join(dir, 'test_long.py'), unittest(['test_long', `open(${JSON.stringify(pidFile)}, "w").write(str(os.getpid())); time.sleep(300)`]))
  await register(page, app.url, dir)
  const url = page.url()
  const startedPid = async () => {
    await expect.poll(() => (existsSync(pidFile) ? readFileSync(pidFile, 'utf8') : ''), { timeout: 60_000 }).not.toBe('')
    return Number(readFileSync(pidFile, 'utf8'))
  }

  await page.getByRole('button', { name: 'Run all' }).click()
  await page.getByRole('button', { name: 'Trust and run' }).click()
  const cancelled = await startedPid()
  expect(alive(cancelled)).toBe(true)
  await page.getByRole('button', { name: 'Cancel execution' }).click()
  await expect.poll(() => alive(cancelled)).toBe(false)

  rmSync(pidFile)
  await page.goto(url)
  await page.getByRole('button', { name: 'Run all' }).click()
  const orphaned = await startedPid()
  await app.stop()
  await expect.poll(() => alive(orphaned)).toBe(false)
  await app.start()
  await page.goto(`${app.url}/history`)
  const rows = page.getByRole('row').filter({ hasText: dir.split(/[\\/]/).pop()! })
  await expect(rows).toHaveCount(2)
  await expect(rows.filter({ hasText: /Running|Queued/ })).toHaveCount(0)
})

test('cleanup: settings persist, preview lists data, pinned runs and project files stay', async ({ page }) => {
  await page.goto(`${app.url}/history`)
  const pin = page.getByRole('switch', { name: 'Pin execution' }).first()
  await pin.click()
  await expect(pin).toBeChecked()
  await page.goto(`${app.url}/settings`)
  await page.getByLabel('Always keep the latest runs per project').fill('3')
  await page.getByLabel('Keep execution records (days, 0 = forever)').fill('30')
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByText('Settings saved')).toBeVisible()
  await page.reload()
  await expect(page.getByLabel('Keep execution records (days, 0 = forever)')).toHaveValue('30')
  await tab(page, 'Data cleanup')
  await page.getByRole('button', { name: 'Preview cleanup' }).click()
  await expect(page.getByText('Nothing is due for cleanup.')).toBeVisible()
  expect(existsSync(join(directories[0], 'test_cfg.py'))).toBe(true)
})
