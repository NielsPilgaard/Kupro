import { expect, test } from '@playwright/test';

// Task 040: the operator backoffice. The operator is the realm's dev operator (kupro-users-0.json), signed in here
// rather than in auth.setup.ts: one test, so one sign-in.
test.use({ storageState: { cookies: [], origins: [] } });

test('operator sees a waitlist sign-up, invites an email, voids it, and finds both in the log', { tag: ['@flow:operator-waitlist', '@flow:operator-invites'] }, async ({ page, request }) => {
  // The site's form posts the same anonymous request; the site isn't part of the E2E stack.
  const waiting = `waitlist-${Date.now()}@e2e.kupro`;
  const joined = await request.post('/api/v1/waitlist', {
    data: { email: waiting, language: 'da', consent: true, consentText: 'E2E', currentTool: 'jira', aiAgents: 'yes' },
  });
  expect(joined.status()).toBe(202);

  await page.goto('/operator', { waitUntil: 'commit' });
  await page.getByRole('textbox', { name: 'Email' }).fill(process.env.KUPRO_OPERATOR ?? 'operator@kupro.local');
  await page.getByRole('textbox', { name: 'Password' }).fill(process.env.KUPRO_OPERATOR_PASSWORD ?? 'operator');
  await page.getByRole('button', { name: /sign in/i }).click();
  await expect(page.getByRole('heading', { name: 'Waitlist' })).toBeVisible();

  // Not confirmed yet: it only shows under that filter.
  await page.getByLabel('Search email').fill(waiting);
  await expect(page.getByText('No one matches these filters.')).toBeVisible();
  await page.getByLabel('Status').selectOption('unconfirmed');
  const row = page.getByTestId('waitlist-row').filter({ hasText: waiting });
  await expect(row).toContainText('Jira');
  await expect(row).toContainText('Yes, daily');
  await expect(row.getByRole('checkbox')).toBeDisabled();

  const invited = `invite-${Date.now()}@e2e.kupro`;
  await page.getByRole('button', { name: 'Invite an email…' }).click();
  const dialog = page.getByRole('dialog', { name: 'Invite an email' });
  await dialog.getByLabel('Email').fill(invited);
  await dialog.getByLabel('Note (optional)').fill('E2E');
  await dialog.getByRole('button', { name: 'Send invite' }).click();
  await expect(page.getByText(`Invite sent to ${invited}`)).toBeVisible();

  await page.getByRole('navigation', { name: 'Kupro operator' }).getByRole('button', { name: 'Invites' }).click();
  const invite = page.getByTestId('invite-row').filter({ hasText: invited });
  await expect(invite).toContainText('Pending');
  await invite.getByRole('button', { name: 'Void' }).click();
  await expect(invite).toContainText('Void');
  await expect(invite.getByRole('button', { name: 'Resend' })).toHaveCount(0);

  await page.getByRole('navigation', { name: 'Kupro operator' }).getByRole('button', { name: 'Log' }).click();
  await expect(page.getByText(`Voided the invite to ${invited}`)).toBeVisible();
  await expect(page.getByText(`Invited ${invited}`)).toBeVisible();

  await page.getByRole('navigation', { name: 'Kupro operator' }).getByRole('button', { name: 'Workspaces' }).click();
  await expect(page.getByRole('heading', { name: 'Workspaces' })).toBeVisible();

  // Task 043's views open; asking needs the beta and a metered AI route, which the stack lacks (flow gap ai-hours).
  await page.getByRole('navigation', { name: 'Kupro operator' }).getByRole('button', { name: 'Hours requests' }).click();
  await expect(page.getByRole('heading', { name: 'Hours requests' })).toBeVisible();
  await page.getByRole('navigation', { name: 'Kupro operator' }).getByRole('button', { name: 'Usage' }).click();
  await expect(page.getByRole('heading', { name: 'Usage' })).toBeVisible();
});
