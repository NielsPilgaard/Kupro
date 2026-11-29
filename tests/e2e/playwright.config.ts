import { cpus } from 'node:os';
import { defineConfig, devices } from '@playwright/test';
import { users } from './tests/users';

// Runs against a live stack: `dotnet aspire run` (SPA on :5180, Keycloak on :8180) or the compose stack (e2e.yml).
// ADR-003 IMP-002. Every test makes its own project, in its worker's own user and workspace, so all run in parallel
// (ADR-023). In CI each shard writes a blob report; e2e.yml merges them.
export default defineConfig({
  testDir: './tests',
  timeout: 60_000,
  fullyParallel: true,
  workers: Math.min(users, cpus().length),
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['line'], ['blob']] : [['list'], ['html', { open: 'never' }]],
  use: {
    baseURL: process.env.KUPRO_WEB_URL ?? 'http://localhost:5180',
    // Keycloak serves the ASP.NET dev certificate locally.
    ignoreHTTPSErrors: true,
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: [
    { name: 'setup', testMatch: /auth\.setup\.ts/, use: { locale: 'en-US' } },
    { name: 'chromium', use: { ...devices['Desktop Chrome'], locale: 'en-US' }, dependencies: ['setup'] },
  ],
});
