import path from 'node:path';
import { defineConfig, devices } from '@playwright/test';
import { apiUrl, e2eRoot, ensureRunEnvironment, repoRoot, webPort, webUrl } from './support/env.ts';

ensureRunEnvironment();

const node = `"${process.execPath}"`;

export default defineConfig({
  testDir: './tests',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  forbidOnly: Boolean(process.env.CI),
  timeout: 90_000,
  expect: { timeout: 15_000 },
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : [['list']],
  globalSetup: './global-setup.ts',
  globalTeardown: './global-teardown.ts',
  use: {
    baseURL: webUrl,
    locale: 'en-US',
    timezoneId: 'Asia/Ho_Chi_Minh',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 1000 } } }],
  webServer: [
    {
      name: 'web',
      command: `${node} node_modules/vite/bin/vite.js --host localhost --port ${webPort} --strictPort`,
      cwd: path.join(repoRoot, 'web'),
      env: { VITE_API_BASE_URL: apiUrl },
      url: webUrl,
      reuseExistingServer: false,
      timeout: 60_000,
    },
    {
      name: 'api',
      command: `${node} scripts/start-api.ts`,
      cwd: e2eRoot,
      url: `${apiUrl}/api/auth/demo-accounts`,
      wait: { stdout: /\[e2e-api\] ready at/ },
      reuseExistingServer: false,
      timeout: 240_000,
      stdout: 'pipe',
    },
  ],
});
