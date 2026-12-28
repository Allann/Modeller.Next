// Smoke tests of the real Electron app (issue #140). Windows only, like the app itself.
//
// Build first: npm run build, server:build, server:bundle and electron:build. The tests then start
// the app from this folder. To test a packaged app, set MODELLER_STUDIO_EXECUTABLE to its .exe.
import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: './tests/smoke',
  timeout: 60_000,
  expect: { timeout: 20_000 },
  // Safe in parallel: each test has its own port, user data folder and workspaces.
  fullyParallel: true,
  workers: 2,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
});
