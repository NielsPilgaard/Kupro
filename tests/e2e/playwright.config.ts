import { cpus } from 'node:os';
import { defineConfig, devices } from '@playwright/test';
import { users } from './tests/users';

// Runs against a live stack: `dotnet aspire run` (SPA on :5180, Keycloak on :8180) or the compose stack (e2e.yml).
// ADR-003 IMP-002. Every test makes its own project, in its worker's own user and workspace, so all run in parallel
// (ADR-023). In CI each shard writes a blob report; e2e.yml merges them.
// KUPRO_STACK=beta runs only `*.beta.spec.ts`, against the beta stack (compose.beta.yaml): private beta and metered AI.
const beta = process.env.KUPRO_STACK === 'beta';
const setup = { name: 'setup', testMatch: /auth\.setup\.ts/, use: { locale: 'en-US' } };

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
    // A click on something covered fails here, not after the whole test timeout (3 min in a slow test, twice with the
    // retry, and a 1 GB trace). The slowest action in a green CI run takes about 2 s.
    actionTimeout: 15_000,
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: beta ? [
    setup,
    {
      name: 'beta',
      testMatch: /\.beta\.spec\.ts/,
      use: {
        ...devices['Desktop Chrome'],
        locale: 'en-US',
        permissions: ['microphone'],
        launchOptions: { args: ['--use-fake-ui-for-media-stream', '--use-fake-device-for-media-stream'] },
      },
      dependencies: ['setup'],
    },
  ] : [
    setup,
    {
      name: 'chromium',
      testIgnore: [/\.mobile\.spec\.ts/, /\.beta\.spec\.ts/],
      use: { ...devices['Desktop Chrome'], locale: 'en-US' },
      dependencies: ['setup'],
    },
    // A 360 px wide touch phone (task 036): `*.mobile.spec.ts` only. Chromium's fake microphone stands in for speech;
    // the stack has no speech model, so what was said is typed into the card's fallback field.
    {
      name: 'mobile',
      testMatch: /\.mobile\.spec\.ts/,
      use: {
        ...devices['Galaxy S8'],
        locale: 'en-US',
        permissions: ['microphone'],
        launchOptions: { args: ['--use-fake-ui-for-media-stream', '--use-fake-device-for-media-stream'] },
      },
      dependencies: ['setup'],
    },
  ],
});
