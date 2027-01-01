import { expect, test, type Page } from '@playwright/test'
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { register } from './helpers'
import { screenshot, TestForge } from './server'

/** Local CI/CD in the packaged application: design, import, run, observe, cancel, deploy, restart. */
test.describe.configure({ mode: 'serial' })
const app = new TestForge(5395)
const project = mkdtempSync(join(tmpdir(), 'tf-ci-'))
const target = mkdtempSync(join(tmpdir(), 'tf-target-'))
const name = project.split(/[\\/]/).pop()!

const yaml = `name: imported
version: 1
parameters:
  - name: greeting
    default: hello
triggers:
  manual: true
stages:
  - name: build
    jobs:
      - name: package
        command: |
          mkdir site
          echo marker-from-build > site/index.txt
          echo building-now
        artifacts:
          - path: site
            name: site
  - name: check
    jobs:
      - name: say
        command: echo done
`

test.beforeAll(async () => {
  writeFileSync(join(project, 'readme.txt'), 'sample')
  await app.start()
})
test.afterAll(async () => {
  await app.dispose()
  for (const d of [project, target]) rmSync(d, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 })
})
test.beforeEach(async ({ page }) => { await app.signIn(page) })

const option = (page: Page, title: string) => page.locator(`.ant-select-dropdown:visible .ant-select-item-option[title="${title}"]`).click()
const chooseProject = async (page: Page) => {
  await page.getByRole('combobox', { name: 'Project' }).click()
  await option(page, name)
}
const state = (page: Page, value: string) => expect(page.locator('h3').getByText(value)).toBeVisible({ timeout: 90_000 })

test('nothing is reachable without signing in', async ({ browser, request }) => {
  expect((await request.get(`${app.url}/api/projects`)).status()).toBe(401)
  const page = await (await browser.newContext()).newPage()
  await page.goto(`${app.url}/pipelines`)
  await expect(page.getByText('Sign in to TestForge')).toBeVisible()
  await page.getByLabel('API token').fill('wrong')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByText('The token was not accepted.')).toBeVisible()
  await page.getByLabel('API token').fill(app.token())
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('button', { name: 'New pipeline' })).toBeVisible()
  await page.context().close()
})

test('design, edit, validate and save a pipeline', async ({ page }) => {
  await register(page, app.url, project)
  await page.goto(`${app.url}/pipelines/new`)
  await chooseProject(page)
  await page.getByLabel('Pipeline name').fill('designed')
  await page.getByLabel('Pipeline name').blur()
  await page.getByRole('button', { name: 'Add stage' }).click()
  await expect(page.getByTestId('stage')).toHaveCount(2)
  await page.getByRole('button', { name: 'Edit job job' }).click()
  await page.getByLabel('Job name').fill('second')
  await page.getByLabel('Script').fill('echo designed-job')
  await page.getByLabel('Retries').fill('1')
  await page.getByLabel('Timeout (seconds)').fill('60')
  await page.getByRole('button', { name: 'Apply' }).click()
  await page.getByRole('switch', { name: 'Git commit' }).click()
  await page.getByRole('button', { name: 'Validate' }).click()
  await expect(page.getByTestId('order')).toContainText('stage/second')
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page).toHaveURL(/\/pipelines\/[0-9a-f-]{36}\/edit$/)

  // Editing persists: reorder, delete and save again.
  await page.reload()
  await expect(page.getByTestId('stage')).toHaveCount(2)
  await page.getByRole('button', { name: 'Move stage stage up' }).click()
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByText('Pipeline saved').first()).toBeVisible()
  await page.getByRole('tab', { name: 'YAML' }).click()
  await expect(page.getByLabel('Pipeline YAML')).toHaveValue(/retry: 1[\s\S]*- name: build/)
  await page.screenshot({ path: screenshot('designer'), fullPage: true })
})

test('import, reject an invalid definition, and export', async ({ page }) => {
  await page.goto(`${app.url}/pipelines/new`)
  await chooseProject(page)
  await page.getByRole('tab', { name: 'YAML' }).click()
  await page.getByLabel('Pipeline YAML').fill('name: broken\nstages:\n  - name: a\n    dependsOn: [a]\n    jobs: [{name: j, command: x}]\n')
  await page.getByRole('button', { name: 'Validate' }).click()
  await expect(page.getByText(/Circular dependency/)).toBeVisible()

  await page.locator('input[type=file]').setInputFiles({ name: 'p.yml', mimeType: 'application/yaml', buffer: Buffer.from(yaml) })
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page).toHaveURL(/\/edit$/)
  const download = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Export YAML' }).click()
  const file = await (await download).path()
  expect(readFileSync(file, 'utf8')).toContain('marker-from-build')
})

test('run, watch the log, download the artifact and compare two runs', async ({ page }) => {
  await page.goto(`${app.url}/pipelines`)
  for (let i = 0; i < 2; i++) {
    await page.goto(`${app.url}/pipelines`)
    await page.getByRole('row', { name: /imported/ }).getByRole('button', { name: 'Run', exact: true }).click()
    // An untrusted project runs nothing.
    if (i === 0) {
      await page.getByRole('button', { name: 'Start' }).click()
      await expect(page.getByText(/Mark the project as trusted/)).toBeVisible()
      await page.goto(`${app.url}/projects`)
      await page.getByRole('link', { name }).click()
      await page.getByRole('button', { name: 'Run all' }).click()
      await page.getByRole('button', { name: 'Trust and run' }).click()
      await expect(page).toHaveURL(/\/executions\//)
      await page.goto(`${app.url}/pipelines`)
      await page.getByRole('row', { name: /imported/ }).getByRole('button', { name: 'Run', exact: true }).click()
    }
    await page.getByRole('button', { name: 'Start' }).click()
    await expect(page).toHaveURL(/\/pipeline-runs\//)
    await state(page, 'Passed')
  }
  await page.getByRole('button', { name: /package/ }).click()
  await expect(page.getByText('building-now')).toBeVisible()
  const download = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Download site' }).click()
  expect((await (await download).path()).length).toBeGreaterThan(0)
  await page.screenshot({ path: screenshot('pipeline-run'), fullPage: true })

  await page.goto(`${app.url}/pipelines`)
  await page.getByRole('tab', { name: 'History' }).click()
  await page.getByRole('row', { name: /imported #1/ }).getByRole('checkbox').check()
  await page.getByRole('row', { name: /imported #2/ }).getByRole('checkbox').check()
  await page.getByRole('button', { name: 'Compare selected' }).click()
  await expect(page.getByRole('dialog').getByRole('row', { name: /build\/package/ })).toBeVisible()
  await page.getByRole('button', { name: 'Close' }).click()
  await page.getByRole('tab', { name: 'Analytics' }).click()
  await expect(page.getByText('Runs per day (last 30 days)')).toBeVisible()
  await page.screenshot({ path: screenshot('pipeline-analytics'), fullPage: true })
})

test('cancel a running pipeline', async ({ page }) => {
  await page.goto(`${app.url}/pipelines/new`)
  await chooseProject(page)
  await page.getByRole('tab', { name: 'YAML' }).click()
  const sleep = process.platform === 'win32' ? 'Start-Sleep -Seconds 90' : 'sleep 90'
  await page.getByLabel('Pipeline YAML').fill(`name: slow\nstages:\n  - name: wait\n    jobs:\n      - name: j\n        command: ${sleep}\n`)
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page).toHaveURL(/\/edit$/)
  await page.goto(`${app.url}/pipelines`)
  await page.getByRole('row', { name: /slow/ }).getByRole('button', { name: 'Run', exact: true }).click()
  await expect(page.getByTestId('job').getByText('Running')).toBeVisible()
  await page.getByRole('button', { name: 'Cancel run' }).click()
  await state(page, 'Cancelled')
})

test('configure a deployment, deploy, restart the application and find everything again', async ({ page }) => {
  await page.goto(`${app.url}/deployments`)
  await page.getByRole('button', { name: 'New deployment' }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('Project').click()
  await option(page, name)
  await dialog.getByLabel('Name', { exact: true }).fill('local-site')
  await dialog.getByLabel('Target directory').fill(target)
  await dialog.getByRole('button', { name: 'Save' }).click()
  await page.getByRole('row', { name: /local-site/ }).getByRole('button', { name: 'Check' }).click()
  await expect(page.getByText('Pre-check passed')).toBeVisible()
  await page.getByRole('row', { name: /local-site/ }).getByRole('button', { name: 'Deploy' }).click()
  await page.getByRole('combobox', { name: 'Artifact' }).click()
  await page.locator('.ant-select-dropdown:visible .ant-select-item-option', { hasText: /^site / }).first().click()
  await page.getByRole('dialog').getByRole('button', { name: 'Deploy' }).click()
  await expect(page.getByText('Deployment succeeded.').first()).toBeVisible()
  expect(readFileSync(join(target, 'index.txt'), 'utf8')).toContain('marker-from-build')

  await app.stop()
  await app.start()
  await page.goto(`${app.url}/pipelines`)
  await expect(page.getByRole('row', { name: /designed/ })).toBeVisible()
  await expect(page.getByRole('row', { name: /imported/ }).getByText('#2')).toBeVisible()
  await page.getByRole('tab', { name: 'History' }).click()
  await expect(page.getByRole('row', { name: /slow #1.*Cancelled/ })).toBeVisible()
  await page.goto(`${app.url}/deployments`)
  await expect(page.getByRole('row', { name: /local-site/ })).toBeVisible()
  expect(existsSync(join(target, '.testforge-deploy.json'))).toBe(true)
})
