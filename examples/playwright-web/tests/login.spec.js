const { test, expect } = require('@playwright/test')

test.describe('sign in', () => {
  test('greets the user', async ({ page }) => {
    await page.goto('/')
    await page.getByLabel('Name').fill('Ada')
    await page.getByRole('button', { name: 'Sign in' }).click()
    await expect(page.locator('#greeting')).toHaveText('Welcome, Ada')
  })
})
