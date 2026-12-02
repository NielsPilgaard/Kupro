import { expect, test } from './fixtures';
import { bearerOf, signInToProject } from './helpers';

// Task 037: the question is asked once in a workspace. auth.setup.ts answers it for every test user; this test asks it
// again, answers yes, and puts the user back as the other tests expect them.
test('the first-run question asks once, and yes gives the thumb button', { tag: ['@flow:first-run'] }, async ({ page }) => {
  await signInToProject(page);
  const authorization = await bearerOf(page);
  await page.request.patch('/api/v1/me', { headers: { authorization }, data: { onboarded: false } });

  try {
    await page.reload();
    const question = page.getByRole('dialog', { name: 'Do you want to talk to Kupro?' });
    await expect(question).toBeVisible();
    const go = question.getByRole('button', { name: 'Continue' });
    await expect(go).toBeDisabled();
    await question.getByRole('radio', { name: /Yes, a big talk button/ }).check();
    await go.click();

    await expect(question).toBeHidden();
    await expect(page.getByText(/Voice is on: the round button/)).toBeVisible();
    // The top bar mic gives way to the round thumb button.
    await expect(page.getByRole('button', { name: /^Talk to Kupro/ })).toHaveCount(1);
    await expect(page.locator('header').getByRole('button', { name: /^Talk to Kupro/ })).toHaveCount(0);

    // Answered: a reload doesn't ask again.
    await page.reload();
    await expect(page.getByRole('navigation', { name: 'Main' })).toBeVisible();
    await expect(page.getByRole('dialog', { name: 'Do you want to talk to Kupro?' })).toHaveCount(0);
  } finally {
    await page.request.patch('/api/v1/me', { headers: { authorization }, data: { onboarded: true, voiceButton: 'topBar' } });
  }
});
