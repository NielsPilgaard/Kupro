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
