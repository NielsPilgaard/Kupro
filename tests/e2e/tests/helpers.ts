import { expect, type Locator, type Page } from '@playwright/test';

/** A project name whose key (its first four letters) is new: every test gets its own project (ADR-023). */
export const projectName = () => `${Array.from({ length: 4 }, () => String.fromCharCode(65 + Math.floor(Math.random() * 26))).join('')} e2e`;

/**
 * Lands in a new project of the worker's workspace (creating the workspace on the user's first run), signed in by
 * auth.setup.ts. Returns the workspace slug and the project key.
 */
export async function signInToProject(page: Page) {
  await page.goto('/');

  const onboarding = page.getByRole('heading', { name: 'Create your workspace' });
  // A phone (the mobile project) has no sidebar; the talk button is on every workspace screen.
  const shell = page.getByRole('navigation', { name: 'Main' }).or(page.getByRole('button', { name: /^Talk to Kupro/ }));
  await expect(onboarding.or(shell).first()).toBeVisible();
  if (await onboarding.isVisible()) {
    await page.getByLabel('Workspace name').fill(`E2E ${crypto.randomUUID().slice(0, 8)}`);
    await page.getByRole('button', { name: 'Create workspace' }).click();
  }
  await expect(page).toHaveURL(/\/w\/[^/]+\//);
  const workspace = new URL(page.url()).pathname.split('/')[2]!;

  const newProject = page.getByRole('main').getByRole('heading', { name: 'New project' });
  if (!(await newProject.isVisible())) await page.goto(`/w/${workspace}/new-project`);
  const list = page.getByRole('tablist', { name: 'View' });
  // A key another run of this user already took shows an error; draw another.
  const taken = page.getByText(/is taken in this workspace/);
  for (let attempt = 1; ; attempt++) {
    await page.getByLabel('Project name').fill(projectName());
    await page.getByRole('button', { name: 'Create project' }).click();
    await expect(list.or(taken)).toBeVisible();
    if (await list.isVisible()) break;
    if (attempt === 3) throw new Error('Three project keys in a row were taken');
  }
  const project = /\/p\/([^/?]+)/.exec(page.url())![1]!;
  return { workspace, project };
}

/** The SPA's bearer token, for seeding through the API: seen on the page's next API call. */
export async function bearerOf(page: Page) {
  const request = page.waitForRequest((r) => r.url().includes('/api/v1/') && !!r.headers()['authorization']);
  await page.reload();
  return (await request).headers()['authorization']!;
}

/** C opens the dialog, Ctrl+Enter creates and opens the panel on the new issue. Returns its key. */
export async function createIssue(page: Page, title: string) {
  await page.keyboard.press('c');
  await page.getByLabel('Title').fill(title);
  await page.keyboard.press('Control+Enter');
  const panel = page.getByRole('complementary');
  await expect(panel.getByLabel('Title')).toHaveValue(title);
  return (await panel.locator('header span.font-mono').textContent())!.trim();
}

/** Board columns and list groups page as they scroll: scrolls `container`'s loading sentinel until `target` has loaded. */
export async function scrollUntilLoaded(container: Locator, target: Locator) {
  await expect(async () => {
    const more = container.getByText('Loading…');
    if (await more.count()) await more.scrollIntoViewIfNeeded();
    await expect(target).toBeVisible({ timeout: 1_000 });
  }).toPass({ timeout: 30_000 });
}
