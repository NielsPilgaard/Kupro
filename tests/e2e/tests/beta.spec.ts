import type { APIRequestContext } from '@playwright/test';
import { expect, test } from './fixtures';

// Task 040, end to end: the app's emails land in the stack's Mailpit (compose.yaml), so the test follows the same links
// a person clicks.
const mailpit = process.env.KUPRO_MAILPIT_URL ?? 'http://localhost:8025';

/** The first match of `pattern` in the newest email to `to` whose subject contains `subject`. */
async function linkIn(request: APIRequestContext, to: string, subject: string, pattern: RegExp) {
  let found: string | undefined;
  await expect(async () => {
    const search = await (await request.get(`${mailpit}/api/v1/search?query=${encodeURIComponent(`to:"${to}"`)}`)).json();
    const message = (search.messages as { ID: string; Subject: string }[]).find((m) => m.Subject.includes(subject));
    expect(message, `an email to ${to} about "${subject}"`).toBeDefined();
    const text: string = (await (await request.get(`${mailpit}/api/v1/message/${message!.ID}`)).json()).Text;
    found = pattern.exec(text)?.[0];
    expect(found).toBeDefined();
  }).toPass({ timeout: 15_000 });
  return found!;
}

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
  const operator = await browser.newContext({ storageState: { cookies: [], origins: [] } });
  const op = await operator.newPage();
  await op.goto('/operator', { waitUntil: 'commit' });
  await op.getByRole('textbox', { name: 'Email' }).fill(process.env.KUPRO_OPERATOR ?? 'operator@kupro.local');
  await op.getByRole('textbox', { name: 'Password' }).fill(process.env.KUPRO_OPERATOR_PASSWORD ?? 'operator');
  await op.getByRole('button', { name: /sign in/i }).click();
  await op.getByLabel('Search email').fill(email);
  const row = op.getByTestId('waitlist-row').filter({ hasText: email });
  await expect(row).toContainText('Waiting');
  await row.getByRole('checkbox').check();
  await op.getByRole('button', { name: 'Invite…' }).click();
  await op.getByRole('dialog', { name: 'Invite 1 person' }).getByRole('button', { name: 'Send invites' }).click();
  await expect(op.getByText('1 invite sent.')).toBeVisible();
  await operator.close();

  // The worker's user opens the invite: it binds to them whatever email it went to.
  const invite = await linkIn(request, email, 'Your place in the Kupro beta', /https?:\/\/\S+\/beta\/invite\?token=\S+/);
  const url = new URL(invite);
  await page.goto(url.pathname + url.search);
  await expect(page.getByRole('heading', { name: 'Your place in the beta is ready' })).toBeVisible();
  await page.getByLabel('Workspace name').fill(`Beta ${crypto.randomUUID().slice(0, 8)}`);
  await page.getByRole('button', { name: 'Create workspace' }).click();
  await expect(page).toHaveURL(/\/w\/[^/]+\//);
});
