import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { bearerOf, signInToProject } from './helpers';

async function seed(page: Page, workspace: string, project: string, issues: object[]) {
  const authorization = await bearerOf(page);
  const response = await page.request.post(`/api/v1/workspaces/${workspace}/issues/bulk`, {
    headers: { authorization },
    data: { issues: issues.map((i) => ({ project, ...i })) },
  });
  expect(response.status(), await response.text()).toBe(201);
  return ((await response.json()) as { key: string }[]).map((i) => i.key);
}

// Task 009: the palette searches the server, with the same filter syntax as the CLI and MCP.
test('search from the palette, then narrow it with a filter', { tag: ['@flow:search', '@flow:filters', '@smoke'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  const word = `zebra${Date.now()}`;
  const [open, done] = await seed(page, workspace, project, [
    { title: `Find the ${word} open`, state: 'todo' },
    { title: `Find the ${word} closed`, state: 'done' },
  ]);

  await page.keyboard.press('Control+k');
  const query = page.getByPlaceholder('Type a command or search issues…');
  await query.fill(word);
  const options = page.getByRole('option');
  await expect(options.filter({ hasText: `Find the ${word} open` })).toBeVisible();
  await expect(options.filter({ hasText: `Find the ${word} closed` })).toBeVisible();

  await query.fill(`state:done ${word}`);
  await expect(options.filter({ hasText: `Find the ${word} closed` })).toBeVisible();
  await expect(options.filter({ hasText: `Find the ${word} open` })).toHaveCount(0);

  await options.filter({ hasText: `Find the ${word} closed` }).click();
  await expect(page.getByRole('complementary').getByLabel('Title')).toHaveValue(`Find the ${word} closed`);
  expect(page.url()).toContain(`issue=${done}`);
  expect(open).toBeTruthy();
});

// Task 012: a change one person makes shows in another browser without a reload.
test('an issue created in one browser shows in another', { tag: ['@flow:realtime'] }, async ({ page, browser }) => {
  const { workspace, project } = await signInToProject(page);
  const other = await browser.newContext({ storageState: await page.context().storageState() });
  const watcher = await other.newPage();
  // Seed only once the watcher has loaded its empty list and joined the hub, so only a push can show the issue.
  const joined = new Promise<void>((resolve) =>
    watcher.on('websocket', (ws) => ws.on('framereceived', (f) => /"type":3,.*"result":true/.test(String(f.payload)) && resolve())),
  );
  await watcher.goto(`/w/${workspace}/p/${project}?view=list`);
  await expect(watcher.getByText('No issues yet. Press C to create one.')).toBeVisible();
  await joined;

  const title = `Realtime ${Date.now()}`;
  await seed(page, workspace, project, [{ title, state: 'todo' }]);

  await expect(watcher.getByText(title)).toBeVisible({ timeout: 15_000 });
  await other.close();
});
