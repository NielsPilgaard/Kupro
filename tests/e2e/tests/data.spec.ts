import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { bearerOf, projectName, signInToProject } from './helpers';

// Task 016: an Owner exports the workspace; the ZIP builds and offers a download.
test('export the workspace', { tag: ['@flow:workspace-export'] }, async ({ page }) => {
  const { workspace } = await signInToProject(page);
  await page.goto(`/w/${workspace}/settings/exports`);
  await page.getByRole('button', { name: 'Export workspace' }).first().click();
  await expect(page.getByRole('link', { name: /^Download \(/ }).first()).toBeVisible({ timeout: 30_000 });
});

// Task 023: the wizard from a file to issues. Every step that needs no decision is continued as it stands.
// `onProjects` answers what the Projects step offers beyond the project's key; `planned` is the final button's text.
async function importFile(page: Page, source: string, file: { name: string; mimeType: string; buffer: Buffer }, onProjects?: () => Promise<void>, planned?: string) {
  const { workspace } = await signInToProject(page);
  await page.goto(`/w/${workspace}/imports/new`);
  await page.getByRole('button', { name: new RegExp(`^${source}`) }).click();
  await page.locator('input[type=file]').first().setInputFiles(file);
  await page.getByRole('button', { name: 'Upload and continue' }).click();

  const run = page.getByRole('button', { name: /^Import [\d,]+ issues?$/ });
  const next = page.getByRole('button', { name: /^Continue to / });
  // Effort asks for every source but a CSV without points: these items have none.
  const noPoints = page.getByRole('checkbox', { name: 'Import items with only story points without effort' });
  // A CSV's project key comes from the source (CSVIMPORT), so a second import into the worker's workspace would take
  // a key that is in use: give the new project a key of its own, as every test gets its own project (ADR-023).
  const key = page.getByRole('textbox', { name: /^Key for / }).first();
  if (onProjects) {
    await expect(key).toBeVisible({ timeout: 20_000 });
    await onProjects();
  }
  for (let step = 0; step < 10 && !(await run.isVisible()); step++) {
    await expect(next.or(run)).toBeVisible({ timeout: 20_000 });
    if (await key.isVisible()) await key.fill(`${projectName().slice(0, 4)}IMP`);
    if (await noPoints.isVisible()) await noPoints.check();
    if (await next.isVisible()) await next.click();
  }
  await expect(run).toBeEnabled({ timeout: 20_000 });
  if (planned) await expect(run).toHaveText(planned);
  // Import saves the mapping, then starts the run: wait for that before the caller reloads the page.
  const started = page.waitForResponse((r) => r.request().method() === 'POST' && /\/imports\/[^/]+\/runs?$/.test(new URL(r.url()).pathname));
  await run.click();
  expect((await started).ok()).toBe(true);
  return workspace;
}

async function found(page: Page, workspace: string, word: string) {
  const authorization = await bearerOf(page);
  await expect(async () => {
    const response = await page.request.get(`/api/v1/workspaces/${workspace}/issues?q=${word}`, { headers: { authorization } });
    // Search also matches similar titles (pg_trgm), such as another run's word in the same workspace: count exact ones.
    const items = ((await response.json()) as { items: { title: string }[] }).items;
    expect(items.filter((i) => i.title.includes(word))).toHaveLength(2);
  }).toPass({ timeout: 60_000 });
}

test('import a CSV file', { tag: ['@flow:csv-import'] }, async ({ page }) => {
  const word = `csvword${Date.now()}`;
  const csv = `Title,Description\nFirst ${word},From a spreadsheet\nSecond ${word},Also from it\n`;
  const workspace = await importFile(page, 'CSV file', { name: 'issues.csv', mimeType: 'text/csv', buffer: Buffer.from(csv) });
  await found(page, workspace, word);
});

// Task 023 acceptance: the wizard's plan is what the run writes, with parents, labels and estimates. The descriptions
// take the file past the proxy's 2 MB limit for other API calls.
test('import a CSV file of 1,000 rows', { tag: ['@flow:csv-import'] }, async ({ page }) => {
  test.slow();
  const prefix = projectName().slice(0, 4);
  const description = 'From a spreadsheet. '.repeat(150);
  const rows = Array.from({ length: 1000 }, (_, i) => {
    const n = i + 1;
    const [type, parent] = n <= 10 ? ['Epic', ''] : n <= 100 ? ['Feature', `${prefix}-${(n % 10) + 1}`] : ['Task', `${prefix}-${(n % 90) + 11}`];
    return `${prefix}-${n},Row ${n},${type},${n % 3 === 0 ? 'Done' : 'To Do'},${parent},"${prefix}-${n % 4}, csv",${n % 8},${description}`;
  });
  const csv = ['Key,Title,Type,Status,Parent,Labels,Estimate,Description', ...rows].join('\n');
  const workspace = await importFile(page, 'CSV file', { name: 'issues.csv', mimeType: 'text/csv', buffer: Buffer.from(csv) }, undefined, 'Import 1,000 issues');

  const headers = { authorization: await bearerOf(page) };
  const api = `/api/v1/workspaces/${workspace}`;
  const id = /\/imports\/([^/]+)/.exec(page.url())![1]!;
  await expect(async () => {
    const { lastRun } = await (await page.request.get(`${api}/imports/${id}`, { headers })).json();
    expect(lastRun).toMatchObject({ kind: 'commit', state: 'succeeded', counts: { issues: 1000 } });
  }).toPass({ timeout: 90_000 });
  // The source key is an alias of the new issue.
  const row = await (await page.request.get(`${api}/issues/${prefix}-500`, { headers })).json();
  expect(row).toMatchObject({ title: 'Row 500', type: 'task', effort: 4, parent: { title: 'Row 61' } });
  expect(row.labels.map((l: string) => l.toLowerCase()).sort()).toEqual([`${prefix.toLowerCase()}-0`, 'csv'].sort());
});

test('import a snapshot', { tag: ['@flow:snapshot-import'] }, async ({ page }) => {
  const word = `snapword${Date.now()}`;
  const key = projectName().slice(0, 4);
  const at = new Date().toISOString();
  const item = (id: string, title: string) =>
    JSON.stringify({ id, project: 'p1', type: 'task', status: 'todo', title: `${title} ${word}`, created: at, updated: at });
  const zip = storedZip({
    'snapshot.json': JSON.stringify({
      format: 1,
      source: { kind: 'e2e-script' },
      createdAt: at,
      projects: [{ id: 'p1', key, name: `Snapshot ${key}` }],
      itemTypes: [{ id: 'task', name: 'Task', level: 0 }],
      statuses: [{ id: 'todo', name: 'To Do', category: 'todo' }],
    }),
    'items/000001.ndjson': `${item('1', 'First')}\n${item('2', 'Second')}\n`,
  });
  const workspace = await importFile(page, 'Snapshot', { name: 'snapshot.zip', mimeType: 'application/zip', buffer: zip });
  await found(page, workspace, word);
});

// Task 055: one source project with an Epic per product. The levels under an Epic that becomes a project fit as they are.
test('Epics become projects', { tag: ['@flow:epics-import'] }, async ({ page }) => {
  const at = new Date().toISOString();
  const shop = projectName();
  const legacy = projectName();
  const item = (id: string, type: string, title: string, parent?: string) =>
    JSON.stringify({ id, key: `#${id}`, project: 'p1', type, status: 'todo', title, parent, created: at, updated: at });
  const types = ['Task', 'Story', 'Feature', 'Epic'];
  const zip = storedZip({
    'snapshot.json': JSON.stringify({
      format: 1,
      source: { kind: 'e2e-script' },
      createdAt: at,
      projects: [{ id: 'p1', name: 'Everything' }],
      itemTypes: types.map((name, level) => ({ id: name, name, level })),
      statuses: [{ id: 'todo', name: 'To Do', category: 'todo' }],
    }),
    'items/000001.ndjson': [
      item('1', 'Epic', shop),
      item('2', 'Feature', 'Checkout', '1'),
      item('3', 'Story', 'Pay by card', '2'),
      item('4', 'Task', 'Call the bank', '3'),
      item('5', 'Epic', legacy),
      item('6', 'Feature', 'Old reports', '5'),
      item('7', 'Task', 'Loose end'),
    ].join('\n'),
  });
  const workspace = await importFile(page, 'Snapshot', { name: 'snapshot.zip', mimeType: 'application/zip', buffer: zip }, async () => {
    await page.getByRole('button', { name: 'Turn all open ones into projects' }).click();
    await page.getByRole('row', { name: legacy }).getByRole('combobox').selectOption({ label: 'Leave out' });
  });

  // Imported, re-parented, conflicts.
  await expect(page.getByRole('row', { name: `${shop.slice(0, 4)} 4 0 0` })).toBeVisible({ timeout: 40_000 });
  await page.goto(`/w/${workspace}/p/${shop.slice(0, 4)}`);
  const main = page.getByRole('main');
  for (const [n, title] of [shop, 'Checkout', 'Pay by card', 'Call the bank'].entries()) {
    await expect(main.getByText(`${shop.slice(0, 4)}-${n + 1}`, { exact: true })).toBeVisible();
    await expect(main.getByText(title, { exact: true }).first()).toBeVisible();
  }
  await expect(page.getByRole('navigation', { name: 'Main' }).getByText(legacy)).toHaveCount(0);
});

// Setup lives on the server: where it was left and what was answered show up in a browser that never saw it.
test('an import setup continues in another browser', { tag: ['@flow:import-resume'] }, async ({ page, browser }, info) => {
  const { workspace } = await signInToProject(page);
  const other = `/w/${workspace}/imports/new`;
  await page.goto(other);
  await page.getByRole('button', { name: /^CSV file/ }).click();
  await page.locator('input[type=file]').first().setInputFiles({ name: 'issues.csv', mimeType: 'text/csv', buffer: Buffer.from('Title,Points\nOne,3\n') });
  await page.getByRole('button', { name: 'Upload and continue' }).click();
  await expect(page.getByRole('button', { name: /^Continue to / })).toBeEnabled({ timeout: 20_000 });
  const id = /\/imports\/([^/]+)\/setup/.exec(page.url())![1]!;
  await page.getByRole('button', { name: /^Step \d+, Effort/ }).click();
  const noPoints = 'Import items with only story points without effort';
  const saved = page.waitForResponse((r) => r.request().method() === 'PUT' && r.url().endsWith(`/imports/${id}/mapping`) && !!r.request().postData()?.includes('"effort":true'));
  await page.getByRole('checkbox', { name: noPoints }).check();
  expect((await saved).ok()).toBe(true);

  // Away and back in the same tab: the answer is not overwritten by the first proposal.
  await page.getByRole('link', { name: 'My issues' }).first().click();
  await page.goBack();
  await expect(page.getByRole('checkbox', { name: noPoints })).toBeChecked();

  const context = await browser.newContext({ storageState: await page.context().storageState(), baseURL: info.project.use.baseURL, locale: 'en-US' });
  const pc2 = await context.newPage();
  await pc2.goto(other);
  await pc2.locator(`a[href$="/imports/${id}/setup"]`).click();
  await expect(pc2.getByRole('checkbox', { name: noPoints })).toBeChecked();
  await context.close();
});

// The wizard's footer lifts the thumb voice button, and both lift toasts. Leaving setup drops only the footer's part.
test('the voice button and toasts stay clear of the import footer, and of each other after it', { tag: ['@flow:import-resume'] }, async ({ page }) => {
  const { workspace } = await signInToProject(page);
  const authorization = await bearerOf(page);
  const setVoiceButton = async (voiceButton: string) =>
    expect((await page.request.patch('/api/v1/me', { headers: { authorization }, data: { voiceButton } })).ok()).toBe(true);
  /** What --toast-bottom comes to in pixels. */
  const clearance = () =>
    page.evaluate(() => {
      const probe = document.body.appendChild(document.createElement('div'));
      probe.style.cssText = 'position:fixed;height:var(--toast-bottom)';
      const { height } = probe.getBoundingClientRect();
      probe.remove();
      return height;
    });
  await setVoiceButton('thumb');
  try {
    await page.goto(`/w/${workspace}/issues`);
    await expect.poll(clearance).toBe(104);
    // Through the app, not a reload: the voice button stays mounted, so nothing sets its part again.
    await page.getByRole('link', { name: 'Import projects' }).click();
    await expect(page.getByRole('button', { name: /^CSV file/ })).toBeVisible();
    const footer = (await page.locator('[data-bottom-bar]').boundingBox())!;
    const thumb = (await page.getByRole('button', { name: /^Talk to Kupro/ }).boundingBox())!;
    expect(thumb.y + thumb.height).toBeLessThanOrEqual(footer.y);
    expect(await clearance()).toBeGreaterThanOrEqual(footer.height + thumb.height);
    await page.getByRole('link', { name: 'My issues' }).first().click();
    await expect(page.getByRole('button', { name: /^CSV file/ })).toHaveCount(0);
    expect(await clearance()).toBe(104);
  } finally {
    await setVoiceButton('topBar');
  }
});

test('a source that refuses the connection can be reconnected', { tag: ['@flow:import-resume'] }, async ({ page }) => {
  const { workspace } = await signInToProject(page);
  await page.goto(`/w/${workspace}/imports/new`);
  await page.getByRole('button', { name: /^Azure DevOps/ }).click();
  await page.getByText('Run the import from your own PC').click();
  await page.getByLabel('Address').fill('https://ado.invalid/acme');
  await expect(page.getByText('kupro import azure-devops --url "https://ado.invalid/acme" --local')).toBeVisible();
  await page.locator('input[type=password]').fill('not-a-token');
  await page.getByRole('button', { name: 'Connect and continue' }).click();
  await expect(page.getByRole('heading', { name: 'Reconnect Azure DevOps' })).toBeVisible({ timeout: 45_000 });
  await expect(page.getByRole('alert')).toBeVisible();
  await expect(page.locator('input[type=password]')).toBeEditable();
});

/** A ZIP with uncompressed entries: enough for a snapshot, no dependency. */
function storedZip(files: Record<string, string>) {
  const crcTable = Array.from({ length: 256 }, (_, n) => {
    let c = n;
    for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    return c >>> 0;
  });
  const crc32 = (data: Buffer) => {
    let c = 0xffffffff;
    for (const byte of data) c = crcTable[(c ^ byte) & 0xff]! ^ (c >>> 8);
    return (c ^ 0xffffffff) >>> 0;
  };
  const local: Buffer[] = [];
  const central: Buffer[] = [];
  let offset = 0;
  for (const [name, text] of Object.entries(files)) {
    const data = Buffer.from(text);
    const path = Buffer.from(name);
    const crc = crc32(data);
    const head = Buffer.alloc(30);
    head.writeUInt32LE(0x04034b50, 0);
    head.writeUInt16LE(20, 4);
    head.writeUInt32LE(crc, 14);
    head.writeUInt32LE(data.length, 18);
    head.writeUInt32LE(data.length, 22);
    head.writeUInt16LE(path.length, 26);
    const entry = Buffer.alloc(46);
    entry.writeUInt32LE(0x02014b50, 0);
    entry.writeUInt16LE(20, 4);
    entry.writeUInt16LE(20, 6);
    entry.writeUInt32LE(crc, 16);
    entry.writeUInt32LE(data.length, 20);
    entry.writeUInt32LE(data.length, 24);
    entry.writeUInt16LE(path.length, 28);
    entry.writeUInt32LE(offset, 42);
    local.push(head, path, data);
    central.push(entry, path);
    offset += head.length + path.length + data.length;
  }
  const size = central.reduce((n, b) => n + b.length, 0);
  const end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0);
  end.writeUInt16LE(Object.keys(files).length, 8);
  end.writeUInt16LE(Object.keys(files).length, 10);
  end.writeUInt32LE(size, 12);
  end.writeUInt32LE(offset, 16);
  return Buffer.concat([...local, ...central, end]);
}
