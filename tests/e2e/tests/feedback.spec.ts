import { expect, test } from './fixtures';
import { bearerOf, linkIn, projectName, signInToProject } from './helpers';

// Task 047 §4 (prototype 07): an Owner adds a site in Settings → Feedback, sees it turn live when the widget loads there,
// moves its button and stops it; the widget's config follows.
test('owner adds a site, sees it go live, moves its button and stops it', { tag: ['@flow:feedback-keys'] }, async ({ page }) => {
  const { workspace, project } = await signInToProject(page);
  const site = `e2e-${Date.now()}.example.com`;

  await page.goto(`/w/${workspace}/settings/feedback`);
  await page.getByTestId('feedback-add').click();
  await page.getByLabel('Address').fill(site);
  await page.getByLabel('Reports go to').selectOption(project);
  await page.getByRole('button', { name: 'Add', exact: true }).click();

  await expect(page.getByRole('tab', { name: 'Install', selected: true })).toBeVisible();
  const line = await page.getByTestId('feedback-snippet').textContent();
  const key = /data-key="(kfb_pub_\w+)"/.exec(line ?? '')?.[1];
  expect(key).toBeTruthy();
  await expect(page.getByTestId('feedback-waiting')).toContainText(site);

  // The widget loading its button on the site, as embed.js does: the page polls and turns green.
  const config = (origin?: string) => page.request.get(`/api/v1/feedback/config?key=${key}`, origin ? { headers: { Origin: origin } } : {});
  expect((await config(`https://${site}`)).ok()).toBe(true);
  await expect(page.getByTestId('feedback-live')).toBeVisible({ timeout: 20_000 });

  await page.getByRole('tab', { name: 'Button' }).click();
  const form = page.getByRole('form', { name: 'Button' });
  await form.getByRole('button', { name: 'Bottom left' }).click();
  await form.getByLabel('Text').fill('Report a bug');
  const saved = page.waitForResponse((r) => r.request().method() === 'PATCH' && r.url().includes('/feedback/keys/'));
  await form.getByRole('button', { name: 'Save' }).click();
  expect((await saved).ok()).toBe(true);
  await expect(form.getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(await (await config()).json()).toMatchObject({ trigger: 'floating', position: 'bottomLeft', buttonText: 'Report a bug', accent: null });

  await page.getByRole('tab', { name: 'Access' }).click();
  await page.getByText(/^For developers/).click();
  page.once('dialog', (dialog) => void dialog.accept());
  await page.getByRole('button', { name: 'Stop the button' }).click();
  await expect(page.getByTestId('feedback-site').filter({ hasText: site }).getByTestId('feedback-status')).toHaveText(/^Stopped/);
  expect((await config()).status()).toBe(401);
});

// Task 047 §3: the reporter has no account, so they follow the links in the emails, signed out.
test('someone who sent feedback confirms their address, hears when it is fixed and stops the emails', { tag: ['@flow:feedback-emails'] }, async ({ page, browser }) => {
  // These emails go with the outbox job: every 2 s in the E2E stack, every 30 s in `aspire run`.
  test.slow();
  const { workspace, project } = await signInToProject(page);
  const headers = { authorization: await bearerOf(page) };
  const site = `e2e-${Date.now()}.example.com`;
  const email = `reporter-${Date.now()}@e2e.kupro`;
  const created = await page.request.post(`/api/v1/workspaces/${workspace}/feedback/keys`, { headers, data: { name: site, project, origins: [site] } });
  expect(created.ok(), await created.text()).toBe(true);
  const { key } = (await created.json()) as { key: string };
  const sent = await page.request.post('/api/v1/feedback', {
    headers: { 'X-Kupro-Feedback-Key': key, Origin: `https://${site}` },
    data: { description: 'The report is empty', reporter: { email } },
  });
  expect(sent.ok(), await sent.text()).toBe(true);
  const { reference, updates } = (await sent.json()) as { reference: string; updates: string };
  expect(updates).toBe('confirm');

  const visitor = await (await browser.newContext({ storageState: { cookies: [], origins: [] } })).newPage();
  await visitor.goto(await linkIn(page.request, email, site, /https?:\S+\/feedback-emails\/confirm\S+/, 45_000));
  await visitor.getByRole('button', { name: 'Yes, email me' }).click();
  await expect(visitor.getByRole('heading', { name: "You'll hear from us" })).toBeVisible();

  const done = await page.request.patch(`/api/v1/workspaces/${workspace}/issues/${reference}`, { headers, data: { state: 'done' } });
  expect(done.ok(), await done.text()).toBe(true);
  await visitor.goto(await linkIn(page.request, email, `fixed (${reference})`, /https?:\S+\/feedback-emails\/stop\S+/, 45_000));
  await visitor.getByRole('button', { name: 'Stop the emails' }).click();
  await expect(visitor.getByRole('heading', { name: 'The emails have stopped' })).toBeVisible();
  await visitor.context().close();
});

// Task 079 (prototype 09): an Owner adds a shared inbox on a site's Notifications tab; it confirms, signed out, and then
// gets an email when a report comes in.
test("an inbox the Owner adds confirms, then hears about the site's new reports", { tag: ['@flow:feedback-notify'] }, async ({ page, browser }) => {
  test.slow();
  const { workspace, project } = await signInToProject(page);
  const headers = { authorization: await bearerOf(page) };
  const site = `e2e-${Date.now()}.example.com`;
  const inbox = `support-${Date.now()}@e2e.kupro`;
  const created = await page.request.post(`/api/v1/workspaces/${workspace}/feedback/keys`, { headers, data: { name: site, project, origins: [site] } });
  expect(created.ok(), await created.text()).toBe(true);
  const { key } = (await created.json()) as { key: string };

  await page.goto(`/w/${workspace}/settings/feedback`);
  await page.getByTestId('feedback-site').filter({ hasText: site }).click();
  await page.getByRole('tab', { name: 'Notifications' }).click();
  await expect(page.getByTestId('notify-target').first().getByTestId('notify-state')).toHaveText('You · your Kupro address');
  await page.getByLabel('Email address').fill(inbox);
  await page.getByRole('button', { name: 'Add', exact: true }).click();
  const row = page.getByTestId('notify-target').filter({ hasText: inbox });
  await expect(row.getByTestId('notify-state')).toHaveText(/^Waiting for them to confirm/);

  const visitor = await (await browser.newContext({ storageState: { cookies: [], origins: [] } })).newPage();
  await visitor.goto(await linkIn(page.request, inbox, `Confirm emails about feedback on ${site}`, /https?:\S+\/feedback-emails\/confirm\S+/, 45_000));
  await visitor.getByRole('button', { name: 'Yes, email me about reports' }).click();
  await expect(visitor.getByRole('heading', { name: "You'll get the reports" })).toBeVisible();
  await visitor.context().close();
  await page.reload();
  await page.getByTestId('feedback-site').filter({ hasText: site }).click();
  await page.getByRole('tab', { name: 'Notifications' }).click();
  await expect(row.getByTestId('notify-state')).toHaveText(/^Confirmed/);

  const sent = await page.request.post('/api/v1/feedback', {
    headers: { 'X-Kupro-Feedback-Key': key, Origin: `https://${site}` },
    data: { description: 'The checkout button does nothing' },
  });
  expect(sent.ok(), await sent.text()).toBe(true);
  const { reference } = (await sent.json()) as { reference: string };
  const link = await linkIn(page.request, inbox, `New report on ${site}: ${reference}`, /https?:\S+\/w\/\S+issue=\S+/, 45_000);
  expect(link).toContain(`issue=${reference}`);
});

// Task 047 §5: Kupro's own button masks what is marked data-sensitive, so everything people write has to be. One word
// goes into every kind of text; wherever a page shows it or names a control by it, it must sit inside a marked element.
// Fields are masked without a mark.
test('what people write is marked sensitive wherever it shows', { tag: ['@flow:own-feedback'] }, async ({ page }) => {
  const { workspace } = await signInToProject(page);
  const headers = { authorization: await bearerOf(page) };
  const word = `Zebra${Date.now()}`;
  const post = async (path: string, data: object) => {
    const response = await page.request.post(`/api/v1/workspaces/${workspace}/${path}`, { headers, data });
    expect(response.ok(), `${path}: ${await response.text()}`).toBe(true);
    return (await response.json()) as { id: string; key: string };
  };
  const day = (offset: number) => new Date(Date.now() + offset * 86_400_000).toISOString().slice(0, 10);
  const project = projectName().slice(0, 4);
  await post('projects', { key: project, name: `${word} project` });
  const sprint = await post('sprints', { project, name: `${word} sprint`, goal: `${word} goal`, startDate: day(-3), endDate: day(10) });
  await post(`sprints/${sprint.id}/start`, {});
  const planned = await post('sprints', { project, name: `${word} next`, startDate: day(11), endDate: day(20) });
  await post('milestones', { project, name: `${word} milestone`, date: day(14) });
  const epic = await post('issues', { project, title: `${word} epic`, type: 'epic', startDate: day(0), dueDate: day(30) });
  await post('issues', { project, title: `${word} feature`, type: 'feature', parent: epic.key, startDate: day(1), dueDate: day(20) });
  const issue = await post('issues', {
    project,
    title: `${word} title`,
    description: `${word} description`,
    labels: [`${word} label`, 'a', `${word} b`],
    assignee: 'me',
    parent: epic.key,
    state: 'todo',
    sprint: sprint.id,
  });
  await post(`issues/${issue.key}/comments`, { body: `${word} comment` });

  /** Each place `word` shows outside a marked element: its text, or a name a report would use for it. */
  const unmarked = () =>
    page.evaluate((word) => {
      const found = new Set<string>();
      let shown = 0;
      const check = (el: Element, what: string, value: string | null) => {
        if (!value?.includes(word) || el.closest('script, style, title')) return;
        shown++;
        if (!el.closest('[data-sensitive], input, textarea, select')) found.add(`${what} on <${el.tagName.toLowerCase()} class="${el.getAttribute('class')?.slice(0, 60)}">: ${value.slice(0, 60)}`);
      };
      const texts = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
      while (texts.nextNode()) check(texts.currentNode.parentElement!, 'text', texts.currentNode.nodeValue);
      for (const name of ['aria-label', 'title', 'alt', 'placeholder']) {
        for (const el of document.querySelectorAll(`[${name}]`)) check(el, name, el.getAttribute(name));
      }
      return { shown, found: [...found] };
    }, word);
  const marked = async (where: string, text: string) => {
    await expect(page.getByText(text).or(page.getByLabel(text)).filter({ visible: true }).first(), where).toBeVisible();
    const { shown, found } = await unmarked();
    expect(shown, where).toBeGreaterThan(0);
    expect.soft(found, where).toEqual([]);
  };

  const w = `/w/${workspace}`;
  for (const [where, path, text] of [
    ['list', `/p/${project}?view=list`, `${word} title`],
    ['board', `/p/${project}?view=board`, `${word} title`],
    ['panel', `/p/${project}?view=list&issue=${issue.key}`, `${word} description`],
    ['my issues', '/my-issues', `${word} title`],
    ['plan', '/plan', `${word} milestone`],
    ['epic plan', `/plan?epic=${epic.key}`, `${word} feature`],
    ['sprints', `/sprints?project=${project}`, `${word} goal`],
    ['sprint review', `/sprints/${sprint.id}`, `${word} title`],
    ['planned sprint', `/sprints/${planned.id}`, `${word} next`],
  ] as const) {
    await page.goto(w + path);
    await marked(where, text);
  }

  await page.goto(`${w}/p/${project}?view=list&issue=${issue.key}`);
  const panel = page.getByRole('complementary');
  await panel.getByRole('tab', { name: 'Activity' }).click();
  await marked('activity', `${word} comment`);
  await panel.getByRole('button', { name: /^Sprint/ }).click();
  await marked('sprint picker', `${word} next`);
  await page.keyboard.press('Escape');
  await panel.getByRole('button', { name: /^Labels/ }).click();
  await marked('label picker', `${word} b`);
  await page.keyboard.press('Escape');
  await page.keyboard.press('Control+k');
  await marked('palette', `${word} project`);
  await page.keyboard.press('Escape');
  await page.goto(`${w}/p/${project}?view=list`);
  await expect(page.getByText(`${word} title`)).toBeVisible();
  await page.keyboard.press('c');
  await marked('create dialog', `${word} project`);
});
