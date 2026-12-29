import { expect, type Page } from '@playwright/test';
import { bearerOf } from './helpers';

/**
 * Someone changes the description while it is being edited (task 091): the save is refused, the draft stays with the
 * change shown above it, and saving over it takes a click. `look` runs while the notice shows.
 */
export async function saveOverANewerDescription(page: Page, workspace: string, project: string, look?: () => Promise<void>) {
  const authorization = await bearerOf(page);
  const issues = `/api/v1/workspaces/${workspace}/issues`;
  const created = await page.request.post(issues, {
    headers: { authorization },
    data: { project, title: 'Import retries', description: '## Goal\n\nA failed import continues where it stopped.\n\n- Retry three times\n- Tell the owner' },
  });
  expect(created.ok()).toBe(true);
  const { key } = (await created.json()) as { key: string };

  await page.goto(`/w/${workspace}/p/${project}?view=list&issue=${key}`);
  const panel = page.getByRole('complementary');
  await expect(panel.getByText('Retry three times')).toBeVisible();
  await page.keyboard.press('e');
  const editor = panel.getByRole('textbox', { name: 'Description' });
  const mine = '## Goal\n\nA failed import continues where it stopped.\n\n- Retry three times\n- Email the owner';
  await editor.fill(mine);

  // From another surface, so the first text is kept and there is a diff to show.
  const other = await page.request.patch(`${issues}/${key}`, {
    headers: { authorization, 'X-Kupro-Client': 'cli' },
    data: { descriptionEdits: [{ old: 'three times', new: 'five times, a minute apart' }], ifVersion: 1 },
  });
  expect(other.ok()).toBe(true);
  await editor.blur();

  const notice = panel.getByRole('alert');
  await expect(notice).toContainText('+- Retry five times, a minute apart');
  await expect(editor).toHaveValue(mine);
  await look?.();

  await editor.fill(mine.replace('three times', 'five times, a minute apart'));
  await notice.getByRole('button', { name: 'Save my text' }).click();
  await expect(notice).toBeHidden();
  await expect(panel.getByText('Retry five times, a minute apart')).toBeVisible();
  await expect(panel.getByText('Email the owner')).toBeVisible();
  const saved = (await (await page.request.get(`${issues}/${key}`, { headers: { authorization } })).json()) as { version: number };
  expect(saved.version).toBe(3);
}
