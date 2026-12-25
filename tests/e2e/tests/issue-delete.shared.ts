import { expect, type Page } from '@playwright/test';
import { bearerOf } from './helpers';

/**
 * Deletes a feature with a task under it from the panel's More menu, on the desktop and on the phone (task 060): the
 * dialog counts, Cancel has the focus, both leave the list, and the old link says who deleted it. The page is a
 * project's.
 */
export async function deleteFromThePanel(page: Page, workspace: string, project: string) {
  const authorization = await bearerOf(page);
  const create = async (data: object) => {
    const response = await page.request.post(`/api/v1/workspaces/${workspace}/issues`, { headers: { authorization }, data: { project, ...data } });
    expect(response.ok()).toBe(true);
    return ((await response.json()) as { key: string }).key;
  };
  const feature = await create({ title: `E2E delete ${Date.now()}`, type: 'feature' });
  const task = await create({ title: 'Goes with it', parent: feature });
  const stays = await create({ title: 'Stays' });

  await page.goto(`/w/${workspace}/p/${project}?view=list&issue=${feature}`);
  const panel = page.getByRole('complementary');
  await panel.getByRole('button', { name: 'More' }).click();
  await panel.getByRole('menuitem', { name: 'Delete issue…' }).click();
  const dialog = page.getByRole('dialog', { name: `Delete ${feature} and its 1 sub-issue? This can't be undone.` });
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Delete 2 issues' }).click();

  await expect(page.getByText(`${feature} deleted`)).toBeVisible();
  await expect(panel).toBeHidden();
  const main = page.getByRole('main');
  await expect(main.getByText(stays)).toBeVisible();
  await expect(main.getByText(feature)).toHaveCount(0);
  await expect(main.getByText(task)).toHaveCount(0);

  await page.goto(`/w/${workspace}/p/${project}?view=list&issue=${feature}`);
  await expect(panel.getByText(`${feature} was deleted by`)).toBeVisible();
}
