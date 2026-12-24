import { defineConfig, devices } from '@playwright/test';
import base from './playwright.config';

// Task 036's release-to-card measurement, against real models: run by scripts/voice-latency.ps1, never in CI.
export default defineConfig({
  ...base,
  workers: 2,
  retries: 0,
  reporter: 'line',
  projects: [
    { name: 'setup', testMatch: /auth\.setup\.ts/, grep: /user [12]$/, use: { locale: 'en-US' } },
    {
      name: 'voice-latency',
      testMatch: /voice-latency\.eval\.ts/,
      use: { ...devices['Desktop Chrome'], locale: 'en-US', permissions: ['microphone'], trace: 'off' },
      dependencies: ['setup'],
    },
  ],
});
