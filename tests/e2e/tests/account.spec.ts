import { test as base } from '@playwright/test';
import { expect, test } from './fixtures';
import { bearerOf, signInToProject } from './helpers';
import { credentials, single } from './users';

// Signs in from nothing as e2e-account, so signing out ends only its own session, not a worker's. With KUPRO_USER
// (production smoke in cd.yml), as that user: a new Keycloak session, so the worker's own one stays signed in.
const account = single ? credentials(1) : { email: 'e2e-account@kupro.local', password: process.env.KUPRO_E2E_PASSWORD ?? 'e2e' };

base('sign in, create the first workspace, sign out', { tag: ['@flow:sign-in', '@flow:onboarding', '@flow:sign-out', '@smoke'] }, async ({ page }) => {
  await page.goto('/', { waitUntil: 'commit' });
  await page.getByRole('textbox', { name: 'Email' }).fill(account.email);
  await page.getByRole('textbox', { name: 'Password' }).fill(account.password);
  await page.getByRole('button', { name: /sign in/i }).click();

  const onboarding = page.getByRole('heading', { name: 'Create your workspace' });
  const shell = page.getByRole('navigation', { name: 'Main' });
  await expect(onboarding.or(shell)).toBeVisible();
  if (await onboarding.isVisible()) {
    await page.getByLabel('Workspace name').fill(`E2E account ${Date.now()}`);
    await page.getByRole('button', { name: 'Create workspace' }).click();
  } else {
    base.info().annotations.push({ type: 'note', description: 'e2e-account has a workspace from an earlier run' });
  }
  await expect(shell).toBeVisible();
  // First visit: the first-run question (task 037) covers the workspace. Skip it; a rerun has answered it already.
  await page
    .getByRole('dialog', { name: 'Do you want to talk to Kupro?' })
    .getByRole('button', { name: 'Skip' })
    .click({ timeout: 10_000 })
    .catch(() => base.info().annotations.push({ type: 'note', description: 'e2e-account answered the first-run question in an earlier run' }));

  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('textbox', { name: 'Email' })).toBeVisible();
  await page.goto('/', { waitUntil: 'commit' });
  await expect(page.getByRole('textbox', { name: 'Email' })).toBeVisible();
});

test('switch the language to Danish and back', { tag: ['@flow:language'] }, async ({ page }) => {
  await signInToProject(page);
  const authorization = await bearerOf(page);
  try {
    await page.goto('/settings');
    const language = page.getByLabel('Language');
    await language.selectOption('da');
    await expect(page.getByRole('heading', { name: 'Indstillinger' })).toBeVisible();
    await page.reload();
    await expect(page.getByRole('heading', { name: 'Indstillinger' })).toBeVisible();
    await page.getByLabel('Sprog').selectOption('en');
    await expect(page.getByRole('heading', { name: 'Settings' })).toBeVisible();
  } finally {
    // The worker's later tests expect English.
    await page.request.patch('/api/v1/me', { headers: { authorization }, data: { locale: 'en' } });
  }
});
