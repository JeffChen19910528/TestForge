import { defineConfig } from '@playwright/test'

export default defineConfig({
  testDir: './e2e',
  // Each file starts its own TestForge server and data directory, so files can run side by side.
  workers: 3,
  fullyParallel: false,
  timeout: 120_000,
  expect: { timeout: 30_000 },
  reporter: [['list'], ['junit', { outputFile: '../artifacts/test-results/e2e.xml' }]],
  outputDir: '../artifacts/test-results/e2e',
  use: { viewport: { width: 1440, height: 900 }, actionTimeout: 20_000, trace: 'retain-on-failure' },
})
