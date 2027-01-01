import { expect, test } from '@playwright/test'
import { TestForge } from './server'

const app = new TestForge(5396)
test.beforeAll(async () => { await app.start() })
test.afterAll(async () => { await app.stop() })

test('the interface switches between English and Traditional Chinese and remembers the choice', async ({ page }) => {
  await app.signIn(page)
  await page.goto(`${app.url}/projects`)
  await expect(page.getByRole('button', { name: 'Add project' })).toBeVisible()

  await page.getByRole('combobox', { name: 'Language' }).click()
  await page.getByTitle('繁體中文').click()
  await expect(page.getByRole('button', { name: '新增專案' })).toBeVisible()
  await expect(page.getByRole('menuitem', { name: '管線' })).toBeVisible()
  await expect(page.locator('html')).toHaveAttribute('lang', 'zh-TW')

  await page.reload()
  await expect(page.getByRole('button', { name: '新增專案' })).toBeVisible()
  await page.screenshot({ path: '../docs/screenshots/zh-tw.png' })

  await page.getByRole('combobox', { name: 'Language' }).click()
  await page.getByTitle('English').click()
  await expect(page.getByRole('button', { name: 'Add project' })).toBeVisible()
})

test.describe('a browser set to Chinese', () => {
  test.use({ locale: 'zh-TW' })
  test('starts in Traditional Chinese', async ({ page }) => {
    await page.goto(app.url)
    await expect(page.getByText('登入 TestForge')).toBeVisible()
  })
})
