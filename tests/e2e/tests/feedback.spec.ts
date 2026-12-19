import { expect, test } from './fixtures';
import { signInToProject } from './helpers';

// Task 047 §4: an Owner makes a feedback key in Settings, moves its button, and revokes it; the widget's config follows.
test('owner creates a feedback key, moves its button and revokes it', { tag: ['@flow:feedback-keys'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  const name = `e2e ${Date.now()}`;

  await page.goto(`/w/${workspace}/settings/feedback`);
  await page.getByLabel('Name', { exact: true }).fill(name);
  await page.getByLabel('Project').selectOption(project);
  await page.getByLabel(/^Allowed sites/).fill('example.com');
  await page.getByRole('button', { name: 'Create key' }).click();
  const key = (await page.getByTestId('feedback-key-created').locator('code').textContent())!.trim();
  expect(key).toMatch(/^kfb_pub_/);
  await expect(page.getByTestId('feedback-snippet')).toContainText(key);

  const row = page.getByTestId('feedback-key').filter({ hasText: name });
  await row.getByRole('button', { name: 'Edit' }).click();
  const form = page.getByRole('form', { name: `Edit ${name}` });
  await form.getByRole('button', { name: 'Bottom left' }).click();
  await form.getByLabel('Button text').fill('Report a bug');
  await form.getByRole('button', { name: 'Save' }).click();
  await expect(form).toHaveCount(0);

  const config = await page.request.get(`/api/v1/feedback/config?key=${key}`);
  expect(await config.json()).toMatchObject({
    trigger: 'floating',
    position: 'bottomLeft',
    buttonText: 'Report a bug',
    accent: null,
  });

  page.once('dialog', (dialog) => void dialog.accept());
  await row.getByRole('button', { name: 'Revoke' }).click();
  await expect(row.getByText(/^Revoked/)).toBeVisible();
  expect((await page.request.get(`/api/v1/feedback/config?key=${key}`)).status()).toBe(401);
});
