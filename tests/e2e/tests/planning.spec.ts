import { expect, test } from './fixtures';
import { bearerOf, signInToProject } from './helpers';

const day = (offset: number) => new Date(Date.now() + offset * 86_400_000).toISOString().slice(0, 10);

// Task 010: plan a sprint for the project and start it.
test('plan a sprint and start it', { tag: ['@flow:sprint-plan'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  const name = `Sprint ${Date.now()}`;
  await page.goto(`/w/${workspace}/sprints?project=${project}`);

  const planned = page.getByRole('region', { name: 'Planned' });
  await planned.getByLabel('Sprint name').fill(name);
  await planned.getByLabel('Start date').fill(day(0));
  await planned.getByLabel('Due date').fill(day(13));
  await planned.getByRole('button', { name: 'Plan sprint' }).click();
  const row = planned.locator('div').filter({ hasText: name }).last();
  await expect(row).toBeVisible();

  await row.getByRole('button', { name: 'Start' }).click();
  await expect(page.getByRole('region', { name })).toBeVisible();
  await expect(page.getByRole('region', { name }).getByRole('button', { name: 'Close sprint' })).toBeVisible();
});

// Task 011: dated epics on the plan, and a milestone added from it.
test('the delivery plan shows a dated epic and takes a milestone', { tag: ['@flow:delivery-plan'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  const authorization = await bearerOf(page);
  const epic = `Epic ${Date.now()}`;
  const created = await page.request.post(`/api/v1/workspaces/${workspace}/issues`, {
    headers: { authorization },
    data: { project, title: epic, type: 'epic', startDate: day(0), dueDate: day(40), effort: 20 },
  });
  expect(created.ok(), await created.text()).toBe(true);

  await page.goto(`/w/${workspace}/plan`);
  await expect(page.getByText(epic).first()).toBeVisible();

  const milestone = `Launch ${Date.now()}`;
  await page.getByLabel('Milestone', { exact: true }).fill(milestone);
  await page.getByLabel('Milestone date').fill(day(20));
  await page.getByRole('button', { name: 'Add milestone' }).click();
  await expect(page.getByText(milestone).first()).toBeVisible();
});

// Task 063: what is still open for a milestone, on the plan and as the list behind it.
test('a milestone counts its open work and opens it as a list', { tag: ['@flow:delivery-plan'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  const headers = { authorization: await bearerOf(page) };
  const api = `/api/v1/workspaces/${workspace}`;
  const seeded = await page.request.post(`${api}/issues/bulk`, {
    headers,
    data: {
      issues: [
        { project, title: 'Workshop material', type: 'feature', startDate: day(0), dueDate: day(60) },
        { project, title: 'Slides', parent: '#0', dueDate: day(-2) },
        { project, title: 'Handouts', parent: '#0', dueDate: day(12) },
        { project, title: 'Follow-up', parent: '#0', dueDate: day(50) },
        { project, title: 'Some day', parent: '#0' },
      ],
    },
  });
  expect(seeded.ok(), await seeded.text()).toBe(true);
  // Its own name, and before the other tests' workspace-wide milestones, which show on this plan too.
  const milestone = `Workshop ${Date.now()}`;
  const [feature, slides] = (await seeded.json()) as { key: string }[];
  const created = await page.request.post(`${api}/milestones`, { headers, data: { name: milestone, date: day(14), project } });
  expect(created.ok(), await created.text()).toBe(true);
  const { id } = (await created.json()) as { id: string };

  await page.goto(`/w/${workspace}/plan?project=${project}&zoom=month`);
  const row = page.locator(`[data-row="${feature!.key}"]`);
  const open = page.getByTitle(`Open issues due by ${milestone},`);
  await expect(open).toHaveText('2 open');
  await expect(row.getByText('1 task overdue')).toBeVisible();

  // Closed elsewhere (an agent, a colleague): the open plan follows.
  const closed = await page.request.patch(`${api}/issues/${slides!.key}`, { headers, data: { state: 'done' } });
  expect(closed.ok(), await closed.text()).toBe(true);
  await expect(open).toHaveText('1 open');
  // Open work that isn't late is no reason for a flag.
  await expect(row.locator('[data-flag]')).toHaveCount(0);

  // Scrolled sideways, the name column stays on top: a milestone's label passes under it.
  const plan = page.getByRole('main', { name: 'Delivery plan' });
  const covered = () =>
    open.evaluate((link) => {
      const r = link.getBoundingClientRect();
      return !link.contains(document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2));
    });
  expect(await covered()).toBe(false);
  const label = (await open.boundingBox())!;
  const left = (await plan.boundingBox())!.x;
  await plan.evaluate((el, by) => el.scrollBy({ left: by }), label.x - left - 100);
  await expect.poll(covered).toBe(true);
  await plan.evaluate((el) => el.scrollTo({ left: 0 }));

  await open.click();
  await expect(page).toHaveURL(/\/issues\?q=/);
  const list = page.getByRole('list', { name: 'Issues' });
  await expect(list.getByText('Handouts')).toBeVisible();
  await expect(list.getByRole('listitem')).toHaveCount(1);

  // By name, closed work included.
  await page.goto(`/w/${workspace}/issues?q=${encodeURIComponent(`due:<=milestone:"${milestone}"`)}`);
  await expect(list.getByText('Slides')).toBeVisible();
  await expect(list.getByRole('listitem')).toHaveCount(2);

  // The milestone moves, then goes: the open list follows, and says why it can't any more.
  const moved = await page.request.patch(`${api}/milestones/${id}`, { headers, data: { date: day(11) } });
  expect(moved.ok(), await moved.text()).toBe(true);
  await expect(list.getByRole('listitem')).toHaveCount(1);
  // The palette's matches go with it: they no longer match anything.
  const palette = page.locator('[cmdk-root]');
  await page.keyboard.press('Control+k');
  await page.getByPlaceholder('Type a command or search issues…').fill(`due:<=milestone:"${milestone}"`);
  await expect(palette.getByText('Slides')).toBeVisible();
  const deleted = await page.request.delete(`${api}/milestones/${id}`, { headers });
  expect(deleted.ok(), await deleted.text()).toBe(true);
  await expect(palette.getByRole('alert')).toContainText(`No milestone '${milestone}'`);
  await expect(palette.getByText('Slides')).toHaveCount(0);
  await page.keyboard.press('Escape');
  await expect(page.getByRole('alert')).toContainText(`No milestone '${milestone}'`);

  // A search that can't run says why.
  await page.goto(`/w/${workspace}/issues?q=${encodeURIComponent('due:<=milestone:"Nowhere"')}`);
  await expect(page.getByRole('alert')).toContainText("No milestone 'Nowhere'");

  // So does the palette.
  await page.keyboard.press('Control+k');
  await page.getByPlaceholder('Type a command or search issues…').fill('due:<=milestone:"Elsewhere"');
  await expect(palette.getByRole('alert')).toContainText("No milestone 'Elsewhere'");
});

// Task 058: an optional hour budget, set and removed in the project's row.
test('a project takes an hour budget on the delivery plan', { tag: ['@flow:delivery-plan'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  await page.goto(`/w/${workspace}/plan?project=${project}`);
  await page.getByRole('button', { name: 'Set hour budget' }).click();
  const form = page.getByRole('form', { name: `Hour budget for ${project}` });
  await form.getByLabel('Hour budget').fill('11,000');
  await form.getByLabel('From (optional)').fill('2027-01-01');
  await form.getByRole('button', { name: 'Save' }).click();
  await expect(form.getByRole('alert')).toHaveText('Give both dates or neither.');
  await form.getByLabel('To (optional)').fill('2031-12-31');
  await form.getByRole('button', { name: 'Save' }).click();

  const use = page.getByRole('button', { name: /of 11,000h planned/ });
  await expect(use).toBeVisible();
  await use.click();
  await form.getByRole('button', { name: 'Remove budget' }).click();
  await expect(page.getByRole('button', { name: 'Set hour budget' })).toBeVisible();
});

// Task 087: without a realtime connection, one's own change still reaches the views already open in this tab.
test('a card moved on the board shows on the plan and the sprints page without realtime', { tag: ['@flow:realtime', '@flow:board-drag'] }, async ({ page }) => {
  await page.setViewportSize({ width: 2000, height: 1000 });
  await page.route('**/api/v1/realtime/**', (route) => route.abort());
  const { workspace, project } = await signInToProject(page);
  const headers = { authorization: await bearerOf(page) };
  const post = async (path: string, data?: object) => {
    const response = await page.request.post(`/api/v1/workspaces/${workspace}${path}`, { headers, data });
    expect(response.ok(), await response.text()).toBe(true);
    return response.json();
  };
  const sprint = (await post('/sprints', { project, name: 'Offline', startDate: day(0), endDate: day(13) })) as { id: string };
  await post(`/sprints/${sprint.id}/start`);
  const issue = { project, title: 'Moved offline', type: 'feature', state: 'inReview', effort: 8, startDate: day(0), dueDate: day(10), sprint: sprint.id };
  const { key } = (await post('/issues', issue)) as { key: string };
  const milestone = `Offline ${Date.now()}`;
  await post('/milestones', { name: milestone, date: day(14), project });

  // Both views are loaded before the move, so only a refetch can change them. In-app links keep them cached.
  const nav = page.getByRole('navigation', { name: 'Main' });
  const main = page.getByRole('main');
  const open = page.getByTitle(`Open issues due by ${milestone},`);
  const openPlan = async () => {
    await nav.getByRole('link', { name: 'Delivery plan' }).click();
    await expect(main.getByText(milestone).first()).toBeVisible();
  };
  const openSprints = async () => {
    await nav.getByRole('link', { name: 'Sprints' }).click();
    await page.getByRole('tab', { name: project, exact: true }).click();
  };
  await page.goto(`/w/${workspace}/plan`);
  await openPlan();
  await expect(open).toHaveText('1 open');
  await openSprints();
  await expect(main.getByText('0h of 8h done')).toBeVisible();

  await nav.locator(`a[href*="/p/${project}"]`).click();
  await page.getByRole('tab', { name: 'Board' }).click();
  const card = page.locator(`article[data-key="${key}"]`);
  await expect(card).toBeVisible();
  const from = (await card.boundingBox())!;
  const to = (await page.locator('section[data-state="done"]').boundingBox())!;
  await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
  await page.mouse.down();
  await page.mouse.move(from.x + from.width / 2 + 10, from.y + from.height / 2 + 10, { steps: 4 });
  await page.mouse.move(to.x + to.width / 2, to.y + 60, { steps: 12 });
  const moved = page.waitForResponse((r) => r.request().method() === 'POST' && r.url().endsWith(`/issues/${key}/move`));
  await page.mouse.up();
  expect((await moved).ok()).toBe(true);

  await openPlan();
  await expect(open).toHaveCount(0);
  await openSprints();
  await expect(main.getByText('8h of 8h done')).toBeVisible();
});
