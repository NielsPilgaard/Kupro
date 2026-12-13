import { expect, test } from './fixtures';
import { linkIn, signInAsOperator } from './helpers';

// Task 040, end to end: the emails land in the stack's Mailpit, so the test follows the same links a person clicks.
test('join the waitlist, confirm, the operator invites, the invitee creates a workspace', { tag: ['@flow:beta-invite'] }, async ({ page, request, browser }) => {
  const email = `beta-${Date.now()}@e2e.kupro`;
  // The site's beta form and its confirm step post these; the site isn't part of the E2E stack.
  const joined = await request.post('/api/v1/waitlist', {
    data: { email, language: 'en', consent: true, consentText: 'E2E', currentTool: 'linear', aiAgents: 'yes' },
  });
  expect(joined.status()).toBe(202);
  const confirm = await linkIn(request, email, 'Confirm your place', /confirm=[^\s&]+/);
  const confirmed = await request.post('/api/v1/waitlist/confirm', { data: { token: decodeURIComponent(confirm.slice('confirm='.length)) } });
  expect(confirmed.status()).toBe(200);

  // The operator invites the entry from the waitlist, in a browser of their own.
  const op = await signInAsOperator(browser);
  await op.getByLabel('Search email').fill(email);
  const row = op.getByTestId('waitlist-row').filter({ hasText: email });
  await expect(row).toContainText('Waiting');
  await row.getByRole('checkbox').check();
  await op.getByRole('button', { name: 'Invite…' }).click();
  await op.getByRole('dialog', { name: 'Invite 1 person' }).getByRole('button', { name: 'Send invites' }).click();
  await expect(op.getByText('1 invite sent.')).toBeVisible();
  await op.context().close();

  const invite = await linkIn(request, email, 'Your place in the Kupro beta', /https?:\/\/\S+\/beta\/invite\?token=\S+/);
  const url = new URL(invite);

  // Someone without an account lands on registration, not sign-in.
  const stranger = await browser.newContext({ storageState: { cookies: [], origins: [] } });
  const registration = await stranger.newPage();
  await registration.goto(url.pathname + url.search, { waitUntil: 'commit' });
  await expect(registration.locator('#password-confirm')).toBeVisible();
  // Tab skips the "show password" eye.
  await registration.locator('#password').press('Tab');
  await expect(registration.locator('#password-confirm')).toBeFocused();
  await stranger.close();

  // The worker's user is signed in, so the invite opens straight away: it binds to them whatever email it went to.
  await page.goto(url.pathname + url.search);
  await expect(page.getByRole('heading', { name: 'Your place in the beta is ready' })).toBeVisible();
  await page.getByLabel('Workspace name').fill(`Beta ${crypto.randomUUID().slice(0, 8)}`);
  await page.getByRole('button', { name: 'Create workspace' }).click();
  await expect(page).toHaveURL(/\/w\/[^/]+\//);
});
