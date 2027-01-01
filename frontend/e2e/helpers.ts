import { expect, type Page } from '@playwright/test'

export async function register(page: Page, url: string, path: string) {
  await page.goto(`${url}/projects`)
  await page.getByRole('button', { name: 'Add project' }).click()
  await page.getByLabel('Project directory').fill(path)
  await page.getByRole('button', { name: 'Register' }).click()
  await expect(page).toHaveURL(/\/projects\/[0-9a-f-]{36}$/)
  await expect(page.getByRole('button', { name: 'Run all' })).toBeVisible()
}

/** Confirms the trust dialog if it appears, then waits for the execution to finish. */
export async function finishRun(page: Page, trust = false) {
  if (trust) await page.getByRole('button', { name: 'Trust and run' }).click()
  await expect(page).toHaveURL(/\/executions\//)
  await expect(page.getByRole('button', { name: 'HTML' })
    .or(page.getByRole('link', { name: 'HTML' }))).toBeVisible({ timeout: 90_000 })
}

export const stat = (page: Page, title: string) =>
  page.locator('.ant-statistic').filter({ has: page.locator('.ant-statistic-title').getByText(title, { exact: true }) }).locator('.ant-statistic-content')
