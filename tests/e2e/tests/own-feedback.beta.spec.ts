import { execFileSync } from 'node:child_process';
import { delimiter } from 'node:path';
import { fileURLToPath } from 'node:url';
import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { bearerOf, createProject, linkIn, signInAsOperator } from './helpers';
import { credentials, userFile, users } from './users';

// Task 047 §5 on the beta stack: Kupro's own feedback button. compose.beta.yaml names the key the server reports
// through. Keys are random, so the test makes one for this stack's address and gives it that value in the database;
// the server looks the key up on every request, so the button is there at the next load.
const KEY = 'kfb_pub_e2eKuproOwnButton0000000';

// The stack as compose.beta.yaml's header starts it; CI's own COMPOSE_* variables win.
const stack = {
  COMPOSE_PROJECT_NAME: 'kupro-e2e',
  COMPOSE_FILE: ['deploy/docker-compose.yaml', 'tests/e2e/compose.yaml', 'tests/e2e/compose.beta.yaml'].join(delimiter),
  COMPOSE_ENV_FILES: 'tests/e2e/e2e.env',
};

function useForKupro(id: string) {
  expect(id).toMatch(/^[0-9a-f-]{36}$/);
  // An earlier run on this stack may hold the value: keys are unique, and the newest run's counts.
  const sql = `UPDATE feedback_keys SET key = 'kfb_pub_' || substr(replace(id::text, '-', ''), 1, 24) WHERE key = '${KEY}';
    UPDATE feedback_keys SET key = '${KEY}' WHERE id = '${id}';`;
  execFileSync(
    'docker',
    ['compose', 'exec', '-T', 'postgres', 'sh', '-c', 'PGPASSWORD="$POSTGRES_PASSWORD" psql -U postgres -d kupro -v ON_ERROR_STOP=1 -1 -f -'],
    // The COMPOSE_* variables name files from the repository's root.
    { cwd: fileURLToPath(new URL('../../..', import.meta.url)), env: { ...stack, ...process.env }, input: sql, stdio: ['pipe', 'pipe', 'inherit'] },
  );
}

async function operatorWorkspace(page: Page, browser: Parameters<typeof signInAsOperator>[0]) {
  const email = `own-feedback-${Date.now()}@e2e.kupro`;
  const op = await signInAsOperator(browser);
  const authorization = await bearerOf(op);
  expect((await op.request.post('/api/v1/operator/invites', { headers: { authorization }, data: { email, language: 'en' } })).ok()).toBe(true);
  await op.context().close();
  const invite = new URL(await linkIn(page.request, email, '', /https?:\/\/\S+\/beta\/invite\?token=\S+/));
  await page.goto(invite.pathname + invite.search);
  await page.getByLabel('Workspace name').fill(`Operator ${crypto.randomUUID().slice(0, 8)}`);
  await page.getByRole('button', { name: 'Create workspace' }).click();
  await expect(page).toHaveURL(/\/w\/[^/]+\//);
  const workspace = new URL(page.url()).pathname.split('/')[2]!;
  return { workspace, project: await createProject(page, workspace) };
}

test('a beta user reports through Kupro’s own button; an Owner gets both screenshots, a Member the masked one', { tag: ['@flow:own-feedback'] }, async ({ page, browser }, info) => {
  test.setTimeout(120_000);
  const { workspace, project } = await operatorWorkspace(page, browser);
  const owner = { authorization: await bearerOf(page) };
  const base = `/api/v1/workspaces/${workspace}`;

  const made = await page.request.post(`${base}/feedback/keys`, {
    headers: owner,
    data: { name: 'Kupro', project, origins: [new URL(page.url()).origin] },
  });
  expect(made.status(), await made.text()).toBe(201);
  useForKupro(((await made.json()) as { id: string }).id);

  // The reporter: a Member, on a list that holds a title nobody else should read in the report.
  const secret = `Zebra${Date.now()}`;
  const seeded = await page.request.post(`${base}/issues`, { headers: owner, data: { project, title: `${secret} salary talk` } });
  expect(seeded.status()).toBe(201);
  const other = ((info.parallelIndex + users / 2) % users) + 1;
  const { email } = credentials(other);
  const invited = await page.request.post(`${base}/members`, { headers: owner, data: { email, role: 'member' } });
  expect(invited.status(), await invited.text()).toBe(201);
  const context = await browser.newContext({ storageState: userFile(other) });
  const reporter = await context.newPage();
  await reporter.goto('/');
  // Signed in and settled: a reload during the round trip to Keycloak would be aborted.
  await expect(reporter.getByRole('heading', { name: 'Kupro is in private beta' }).or(reporter.getByRole('navigation', { name: 'Main' }))).toBeVisible();
  const member = { authorization: await bearerOf(reporter) };
  expect((await reporter.request.post(`/api/v1/invites/${((await invited.json()) as { id: string }).id}/accept`, { headers: member })).ok()).toBe(true);

  await reporter.goto(`/w/${workspace}/p/${project}?view=list`);
  await reporter.getByText(`${secret} salary talk`).click();
  await reporter.getByRole('complementary').getByRole('button', { name: 'Close' }).click();
  await reporter.getByTestId('feedback-open').click();

  // Typing in the dialog stays there: "c" opens no create dialog behind it.
  const said = `The close button is slow ${Date.now()}`;
  await reporter.getByTestId('feedback-text').pressSequentially(said);
  await expect(reporter.getByRole('textbox', { name: 'Title', exact: true })).toHaveCount(0);
  await reporter.getByTestId('feedback-screenshot').click();
  await expect(reporter.getByTestId('feedback-mark')).toBeVisible();

  const posted = reporter.waitForRequest((r) => r.method() === 'POST' && r.url().endsWith('/api/v1/me/feedback'));
  await reporter.getByTestId('feedback-send').click();
  const { screenshot, ...rest } = (await posted).postDataJSON() as { screenshot: { masked: string; raw: string } };
  expect(screenshot.raw).not.toBe(screenshot.masked);
  // Neither what people wrote nor the workspace's address is in the text parts.
  expect(JSON.stringify(rest)).not.toContain(secret);
  expect(JSON.stringify(rest)).not.toContain(workspace);
  await expect(reporter.getByTestId('feedback-toast')).toBeVisible();

  const found = (await (await page.request.get(`${base}/issues`, { headers: owner, params: { q: said } })).json()) as { items: { key: string }[] };
  expect(found.items).toHaveLength(1);
  const key = found.items[0]!.key;
  const ownersView = await page.request.get(`${base}/feedback/reports/${key}`, { headers: owner });
  expect(ownersView.ok()).toBe(true);
  const report = (await ownersView.json()) as { rawScreenshot: string; reporter: { email: string } };
  expect(report.reporter.email).toBe(email);

  // The masked picture is in the description, for everyone; the raw one answers Owners only.
  const { description } = (await (await page.request.get(`${base}/issues/${key}`, { headers: member })).json()) as { description: string };
  const masked = /attachment:([0-9a-f-]{36})/.exec(description)?.[1];
  expect(masked).toBeTruthy();
  const picture = async (id: string, headers: Record<string, string>) => (await page.request.get(`${base}/attachments/${id}`, { headers })).status();
  expect([await picture(masked!, owner), await picture(report.rawScreenshot, owner)]).toEqual([200, 200]);
  expect([await picture(masked!, member), await picture(report.rawScreenshot, member)]).toEqual([200, 404]);
  expect((await page.request.get(`${base}/feedback/reports/${key}`, { headers: member })).status()).toBe(403);

  // nginx lets a report of two full screenshots through to the API, which is the one to refuse it.
  const large = await reporter.request.post('/api/v1/me/feedback', {
    headers: member,
    data: { description: 'Large', screenshot: { contentType: 'image/webp', masked: 'A'.repeat(6_500_000), raw: 'A'.repeat(6_500_000) }, actions: [], context: {}, outline: '' },
  });
  expect(large.status()).toBe(400);
  await context.close();
});
