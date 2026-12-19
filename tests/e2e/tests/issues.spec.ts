import { expect, test } from './fixtures';
import { bearerOf, createIssue, signInToProject } from './helpers';

// Task 039 flows: edit an issue's fields, relate it, comment, and read what happened in its activity.
test('edit fields, relate, comment and read the activity', { tag: ['@flow:issue-edit', '@flow:relations', '@flow:comments', '@flow:activity', '@flow:project-create', '@smoke'] }, async ({ page }) => {
  await signInToProject(page);
  const run = Date.now();
  const target = await createIssue(page, `E2E target ${run}`);
  await page.keyboard.press('Escape');
  const key = await createIssue(page, `E2E edit ${run}`);
  const panel = page.getByRole('complementary');

  // Title: Enter saves. Priority: the chip's picker.
  const saved = () => page.waitForResponse((r) => r.request().method() === 'PATCH' && r.url().endsWith(`/issues/${key}`) && r.ok());
  let save = saved();
  await panel.getByLabel('Title').fill(`E2E edited ${run}`);
  await panel.getByLabel('Title').press('Enter');
  await save;
  save = saved();
  await panel.getByRole('button', { name: /^Priority:/ }).click();
  await page.getByRole('option', { name: 'High' }).click();
  await save;
  await expect(panel.getByRole('button', { name: /^Priority:/ })).toContainText('High');

  // Relation: blocks the other issue.
  await panel.getByRole('tab', { name: /Relations/ }).click();
  // Found by key with the search box, then picked from the hits (task 046).
  const find = panel.getByRole('combobox', { name: 'Issue key' });
  await find.fill(target);
  await expect(panel.getByRole('option', { name: new RegExp(target) })).toBeVisible();
  await find.press('Enter');
  await expect(panel.getByRole('button', { name: new RegExp(`E2E target ${run}$`) })).toBeVisible();

  // Comment, then the activity shows it with the edits.
  await panel.getByRole('tab', { name: 'Activity' }).click();
  const feed = panel.getByRole('region', { name: 'Activity' });
  await feed.getByLabel('Comment').fill(`Looks good ${run}`);
  await feed.getByRole('button', { name: 'Comment' }).click();
  await expect(feed.getByText(`Looks good ${run}`)).toBeVisible();
  await expect(feed.getByText(/changed priority/i)).toBeVisible();

  // Survives a reload: it reached the API.
  await page.reload();
  await expect(page.getByRole('complementary').getByLabel('Title')).toHaveValue(`E2E edited ${run}`);
});

test('sub-issues show under their parent with progress', { tag: ['@flow:sub-issues'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  const authorization = await bearerOf(page);
  const create = async (data: object) => {
    const response = await page.request.post(`/api/v1/workspaces/${workspace}/issues`, { headers: { authorization }, data: { project, ...data } });
    expect(response.ok(), await response.text()).toBe(true);
    return ((await response.json()) as { key: string }).key;
  };
  const parent = await create({ title: `E2E parent ${Date.now()}`, type: 'feature' });
  await create({ title: 'E2E child', parent, state: 'done' });
  await create({ title: 'E2E child two', parent });

  await page.goto(`/w/${workspace}/p/${project}?view=list&issue=${parent}`);
  const panel = page.getByRole('complementary');
  await panel.getByRole('tab', { name: /Subtasks/ }).click();
  await expect(panel.getByRole('tab', { name: /Subtasks/ })).toContainText('1/2');
  await expect(panel.getByRole('region', { name: 'Subtasks' }).getByRole('button', { name: /E2E child$/ })).toBeVisible();
});

// Task 068: a click on the page outside the panel closes it; a click on another row switches to that issue.
test('a click outside the issue panel closes it', { tag: ['@flow:panel-outside'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  const authorization = await bearerOf(page);
  const create = async (title: string) => {
    const response = await page.request.post(`/api/v1/workspaces/${workspace}/issues`, { headers: { authorization }, data: { project, title } });
    expect(response.ok(), await response.text()).toBe(true);
    return ((await response.json()) as { key: string }).key;
  };
  const run = Date.now();
  const first = await create(`E2E outside one ${run}`);
  const second = await create(`E2E outside two ${run}`);

  await page.goto(`/w/${workspace}/p/${project}?view=list&issue=${first}`);
  const panel = page.getByRole('complementary');
  await expect(panel).toContainText(first);
  await page.getByRole('heading', { level: 2 }).first().click();
  await expect(panel).toBeHidden();
  await expect(page).not.toHaveURL(/issue=/);

  await page.getByText(`E2E outside one ${run}`).click();
  await expect(panel).toContainText(first);
  await page.getByText(`E2E outside two ${run}`).click();
  await expect(panel).toContainText(second);
  await expect(page).toHaveURL(new RegExp(`issue=${second}`));
});

// Task 008: a file dropped on the comment box uploads to storage and shows in the comment.
test('drop an image on a comment to attach it', { tag: ['@flow:attachments'] }, async ({ page }) => {
  await signInToProject(page);
  await createIssue(page, `E2E attach ${Date.now()}`);
  const panel = page.getByRole('complementary');
  await panel.getByRole('tab', { name: 'Activity' }).click();
  const feed = panel.getByRole('region', { name: 'Activity' });
  const box = feed.getByLabel('Comment');

  // A 1×1 PNG.
  const png = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==';
  const dataTransfer = await page.evaluateHandle((data) => {
    const bytes = Uint8Array.from(atob(data), (c) => c.charCodeAt(0));
    const transfer = new DataTransfer();
    transfer.items.add(new File([bytes], 'dot.png', { type: 'image/png' }));
    return transfer;
  }, png);
  await box.dispatchEvent('drop', { dataTransfer });
  await expect(box).toHaveValue(/attachment:/, { timeout: 15_000 });
  await feed.getByRole('button', { name: 'Comment' }).click();

  const image = feed.locator('img[alt="dot.png"]');
  await expect(image).toBeVisible();
  await expect.poll(() => image.evaluate((img: HTMLImageElement) => img.naturalWidth)).toBe(1);
});
