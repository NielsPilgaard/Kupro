import { expect, test as setup } from '@playwright/test';
import { bearerOf } from './helpers';
import { credentials, userFile, users } from './users';

// One Keycloak sign-in per user and run; the tests reuse its SSO cookie. Signing in once per test trips Keycloak's
// brute-force detection (user_temporarily_disabled) when tests start back to back.
for (let n = 1; n <= users; n++) {
  setup(`sign in user ${n}`, async ({ page }) => {
    const { email, password } = credentials(n);
    // The app redirects to Keycloak straight away, which can abort a goto that waits for `load`.
    await page.goto('/', { waitUntil: 'commit' });
    await page.getByRole('textbox', { name: 'Email' }).fill(email);
    await page.getByRole('textbox', { name: 'Password' }).fill(password);
    await page.getByRole('button', { name: /sign in/i }).click();
    // The beta stack (compose.beta.yaml) shows a user without a workspace the private beta instead of the form.
    const landed = page.getByRole('heading', { name: /^(Create your workspace|Kupro is in private beta)$/ }).or(page.getByRole('navigation', { name: 'Main' }));
    await expect(landed).toBeVisible();
    // The first-run question (task 037) would cover every test's first screen; first-run.spec.ts asks it on purpose.
    const answered = await page.request.patch('/api/v1/me', { headers: { authorization: await bearerOf(page) }, data: { onboarded: true } });
    expect(answered.ok()).toBe(true);
    await page.context().storageState({ path: userFile(n) });
  });
}
