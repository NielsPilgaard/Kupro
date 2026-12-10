import { expect, test as setup } from '@playwright/test';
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
    // The app's first signed-in API call carries the token; a reload before it would break the sign-in callback.
    const signedIn = page.waitForRequest((r) => r.url().includes('/api/v1/') && !!r.headers()['authorization']);
    await page.getByRole('button', { name: /sign in/i }).click();
    const authorization = (await signedIn).headers().authorization ?? '';
    // The first-run question (task 037) would cover every test's first screen; first-run.spec.ts asks it on purpose.
    // English: the tests read English labels, and production's smoke user may have been set up from a Danish browser.
    const answered = await page.request.patch('/api/v1/me', { headers: { authorization }, data: { onboarded: true, locale: 'en' } });
    expect(answered.ok()).toBe(true);
    await page.reload();
    // The beta stack (compose.beta.yaml) shows a user without a workspace the private beta instead of the form.
    const landed = page.getByRole('heading', { name: /^(Create your workspace|Kupro is in private beta)$/ }).or(page.getByRole('navigation', { name: 'Main' }));
    await expect(landed).toBeVisible();
    await page.context().storageState({ path: userFile(n) });
  });
}
