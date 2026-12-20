import { expect, test } from './fixtures';
import { signInToProject } from './helpers';

// Task 047 §4 (prototype 07): an Owner adds a site in Settings → Feedback, sees it turn live when the widget loads there,
// moves its button and stops it; the widget's config follows.
test('owner adds a site, sees it go live, moves its button and stops it', { tag: ['@flow:feedback-keys'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  const site = `e2e-${Date.now()}.example.com`;

  await page.goto(`/w/${workspace}/settings/feedback`);
  await page.getByTestId('feedback-add').click();
  await page.getByLabel('Address').fill(site);
  await page.getByLabel('Reports go to').selectOption(project);
  await page.getByRole('button', { name: 'Add', exact: true }).click();

  await expect(page.getByRole('tab', { name: 'Install', selected: true })).toBeVisible();
  const line = await page.getByTestId('feedback-snippet').textContent();
  const key = /data-key="(kfb_pub_\w+)"/.exec(line ?? '')?.[1];
  expect(key).toBeTruthy();
  await expect(page.getByTestId('feedback-waiting')).toContainText(site);

  // The widget loading its button on the site, as embed.js does: the page polls and turns green.
  const config = (origin?: string) => page.request.get(`/api/v1/feedback/config?key=${key}`, origin ? { headers: { Origin: origin } } : {});
  expect((await config(`https://${site}`)).ok()).toBe(true);
  await expect(page.getByTestId('feedback-live')).toBeVisible({ timeout: 20_000 });

  await page.getByRole('tab', { name: 'Button' }).click();
  const form = page.getByRole('form', { name: 'Button' });
  await form.getByRole('button', { name: 'Bottom left' }).click();
  await form.getByLabel('Text').fill('Report a bug');
  const saved = page.waitForResponse((r) => r.request().method() === 'PATCH' && r.url().includes('/feedback/keys/'));
  await form.getByRole('button', { name: 'Save' }).click();
  expect((await saved).ok()).toBe(true);
  await expect(form.getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(await (await config()).json()).toMatchObject({ trigger: 'floating', position: 'bottomLeft', buttonText: 'Report a bug', accent: null });

  await page.getByRole('tab', { name: 'Access' }).click();
  await page.getByText(/^For developers/).click();
  page.once('dialog', (dialog) => void dialog.accept());
  await page.getByRole('button', { name: 'Stop the button' }).click();
  await expect(page.getByTestId('feedback-site').filter({ hasText: site }).getByTestId('feedback-status')).toHaveText(/^Stopped/);
  expect((await config()).status()).toBe(401);
});
