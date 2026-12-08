import { expect, test } from './fixtures';
import type { Page } from '@playwright/test';
import { signInToProject } from './helpers';

// Members lives in the Settings area: one Settings link in the sidebar, then its own menu (task 046).
async function openMembers(page: Page) {
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Settings' }).click();
  await page.getByRole('navigation', { name: 'Settings menu' }).getByRole('link', { name: 'Members' }).click();
}

// Task 018: a guest with billing access is free, so the seat count doesn't move.
test('owner invites a guest with billing access and the seat count stays the same', { tag: ['@flow:invite', '@flow:guest', '@flow:billing-access'] }, async ({ page }) => {
  await signInToProject(page);
  await openMembers(page);
  const seats = page.getByTestId('member-counts').locator('span').first();
  await expect(seats).toContainText('seat');
  const before = await seats.textContent();

  const email = `guest-${Date.now()}@e2e.kupro`;
  const form = page.locator('form').filter({ hasText: 'Invite someone' });
  await form.getByLabel('Email').fill(email);
  await form.getByLabel('Role').selectOption('guest');
  await form.getByRole('checkbox', { name: /Billing access/ }).check();
  await form.getByRole('button', { name: 'Send invite' }).click();

  const invite = page.getByTestId('member-row').filter({ hasText: email });
  await expect(invite.getByLabel(/Role of/)).toHaveValue('guest');
  await expect(invite.getByRole('checkbox', { name: 'Billing access' })).toBeChecked();
  await expect(seats).toHaveText(before!);

  // Deactivate the invite again, so reruns stay under the guest cap.
  await invite.getByRole('button', { name: 'Deactivate' }).click();
  await invite.getByRole('alertdialog').getByRole('button', { name: 'Deactivate' }).click();
  await expect(page.getByTestId('member-row').filter({ hasText: email }).getByLabel(/Role of/)).toHaveCount(0);
});

test('owner changes an invite’s role', { tag: ['@flow:role-change'] }, async ({ page }) => {
  await signInToProject(page);
  await openMembers(page);

  const email = `member-${Date.now()}@e2e.kupro`;
  const form = page.locator('form').filter({ hasText: 'Invite someone' });
  await form.getByLabel('Email').fill(email);
  await form.getByLabel('Role').selectOption('member');
  await form.getByRole('button', { name: 'Send invite' }).click();

  const invite = page.getByTestId('member-row').filter({ hasText: email });
  const role = invite.getByLabel(/Role of/);
  await expect(role).toHaveValue('member');
  const saved = page.waitForResponse((r) => r.request().method() === 'PATCH' && r.url().includes('/members/') && r.ok());
  await role.selectOption('owner');
  await saved;
  await page.reload();
  await expect(page.getByTestId('member-row').filter({ hasText: email }).getByLabel(/Role of/)).toHaveValue('owner');

  // Deactivate it again, so reruns don't pile up invites.
  await invite.getByRole('button', { name: 'Deactivate' }).click();
  await invite.getByRole('alertdialog').getByRole('button', { name: 'Deactivate' }).click();
  await expect(page.getByTestId('member-row').filter({ hasText: email }).getByLabel(/Role of/)).toHaveCount(0);
});
