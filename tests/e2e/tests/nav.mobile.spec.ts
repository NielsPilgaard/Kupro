import { expect, test } from './fixtures';
import { bearerOf, signInToProject } from './helpers';

// Task 042 on a 360 px touch phone (the mobile project): the tab bar replaces the hidden sidebar. Every sidebar place
// is reachable by touch, the bar stays visible over an open issue, and the thumb button sits clear of it.
test('phone navigation: tab bar, Projects and More sheets, over an issue, beside the thumb button', { tag: ['@flow:phone-nav'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  const authorization = await bearerOf(page);
  const created = await page.request.post(`/api/v1/workspaces/${workspace}/issues`, {
    headers: { authorization },
    data: { project, title: `E2E phone nav ${Date.now()}` },
  });
  expect(created.ok()).toBe(true);
  const { key } = (await created.json()) as { key: string };
  // Seeded straight after sign-in, possibly before the realtime connection joined: load the list afresh.
  await page.reload();
  await expect(page.getByText(key)).toBeVisible();

  const viewport = page.viewportSize()!;
  // Nothing is wider than the phone: a wider page widens the layout viewport, and the fixed bar with it.
  const fits = async () => expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(viewport.width);
  const bar = page.getByRole('navigation', { name: 'Main' });
  await expect(bar).toBeVisible();
  const projects = bar.getByRole('button', { name: 'Projects' });
  const more = bar.getByRole('button', { name: 'More' });
  // On a project page the Projects tab is the current one.
  await expect(projects).toHaveAttribute('aria-current', 'page');
  await fits();
  const barBox = (await bar.boundingBox())!;
  expect(Math.round(barBox.y + barBox.height)).toBe(viewport.height);

  // One tap to the places used most.
  await bar.getByRole('link', { name: 'Plan' }).tap();
  await expect(page).toHaveURL(new RegExp(`/w/${workspace}/plan`));
  await fits();
  await expect(bar.getByRole('link', { name: 'Plan' })).toHaveAttribute('aria-current', 'page');
  await bar.getByRole('link', { name: 'Sprints' }).tap();
  await expect(page).toHaveURL(new RegExp(`/w/${workspace}/sprints`));
  await fits();

  // Projects opens a sheet above the bar; a second tap closes it and focus returns to the tab.
  await projects.tap();
  const projectSheet = page.getByRole('dialog', { name: 'Projects' });
  await expect(projectSheet).toBeVisible();
  await expect(projects).toHaveAttribute('aria-expanded', 'true');
  expect(Math.round((await projectSheet.boundingBox())!.y + (await projectSheet.boundingBox())!.height)).toBeLessThanOrEqual(Math.round(barBox.y));
  await projects.tap();
  await expect(projectSheet).toBeHidden();
  await expect(projects).toBeFocused();

  // A project, then an issue: the issue fills the screen above the bar, and a tab leaves it.
  await projects.tap();
  await projectSheet.getByRole('link', { name: new RegExp(project) }).tap();
  await expect(page).toHaveURL(new RegExp(`/p/${project}`));
  await expect(projectSheet).toBeHidden();
  await page.getByText(key).tap();
  const panel = page.getByRole('complementary');
  await expect(panel.getByLabel('Title')).toHaveValue(/^E2E phone nav/);
  const panelBox = (await panel.boundingBox())!;
  expect(Math.round(panelBox.y + panelBox.height)).toBeLessThanOrEqual(Math.round(barBox.y));
  await expect(bar).toBeVisible();
  await bar.getByRole('link', { name: 'My issues' }).tap();
  await expect(page).toHaveURL(new RegExp(`/w/${workspace}/my-issues`));
  await fits();
  await expect(panel).toBeHidden();

  // More is "Go to": the places visited last, the rest of the sidebar, and search at the bottom. Escape closes it and
  // returns focus.
  await more.tap();
  const moreSheet = page.getByRole('dialog', { name: 'More' });
  for (const name of ['Members', 'AI', 'Settings']) await expect(moreSheet.getByRole('link', { name, exact: true })).toBeVisible();
  await expect(moreSheet.getByRole('button', { name: 'Sign out' })).toBeVisible();
  const find = moreSheet.getByRole('searchbox', { name: 'Search issues, projects and pages' });
  await expect(find).toBeVisible();
  // Not focused on open: the phone keyboard would cover half the sheet.
  await expect(find).not.toBeFocused();
  await page.keyboard.press('Escape');
  await expect(moreSheet).toBeHidden();
  await expect(more).toBeFocused();

  // Recent: the project visited a moment ago is one tap away.
  await more.tap();
  await moreSheet.getByRole('link', { name: new RegExp(project) }).tap();
  await expect(page).toHaveURL(new RegExp(`/p/${project}`));
  await expect(moreSheet).toBeHidden();

  // Search finds pages and issues in place.
  await more.tap();
  await find.fill('memb');
  await moreSheet.getByRole('link', { name: 'Members', exact: true }).tap();
  await expect(page).toHaveURL(new RegExp(`/w/${workspace}/members`));
  await fits();
  await expect(more).toHaveAttribute('aria-current', 'page');
  await more.tap();
  await find.fill(key);
  await moreSheet.getByRole('button', { name: new RegExp(key) }).tap();
  await expect(moreSheet).toBeHidden();
  await expect(panel.getByLabel('Title')).toHaveValue(/^E2E phone nav/);
  await page.keyboard.press('Escape');

  // With the thumb button, it sits above the bar, not on it.
  try {
    expect((await page.request.patch('/api/v1/me', { headers: { authorization }, data: { voiceButton: 'thumb' } })).ok()).toBe(true);
    await page.reload();
    // Until the profile loads, the small top bar button (same name) shows; wait for the round one.
    const thumb = page.getByRole('button', { name: /^Talk to Kupro/ });
    await expect.poll(async () => (await thumb.boundingBox())?.height ?? 0).toBeGreaterThanOrEqual(48);
    const thumbBox = (await thumb.boundingBox())!;
    expect(thumbBox.y + thumbBox.height).toBeLessThanOrEqual(barBox.y);
  } finally {
    await page.request.patch('/api/v1/me', { headers: { authorization }, data: { voiceButton: 'topBar' } });
  }
});
