import { expect, type APIRequestContext, type Browser, type Locator, type Page } from '@playwright/test';

/** A project name whose key (its first four letters) is new: every test gets its own project (ADR-023). */
export const projectName = () => `${Array.from({ length: 4 }, () => String.fromCharCode(65 + Math.floor(Math.random() * 26))).join('')} e2e`;

/**
 * Lands in a new project of the worker's workspace (creating the workspace on the user's first run), signed in by
 * auth.setup.ts. Returns the workspace slug and the project key.
 */
export async function signInToProject(page: Page) {
  await page.goto('/');

  const onboarding = page.getByRole('heading', { name: 'Create your workspace' });
  // The sidebar on a desktop, the tab bar on a phone (task 042).
  const shell = page.getByRole('navigation', { name: 'Main' });
  await expect(onboarding.or(shell)).toBeVisible();
  if (await onboarding.isVisible()) {
    await page.getByLabel('Workspace name').fill(`E2E ${crypto.randomUUID().slice(0, 8)}`);
    await page.getByRole('button', { name: 'Create workspace' }).click();
  }
  await expect(page).toHaveURL(/\/w\/[^/]+\//);
  const workspace = new URL(page.url()).pathname.split('/')[2]!;
  return { workspace, project: await createProject(page, workspace) };
}

/** Creates a project in `workspace` and lands in it. Returns its key. */
export async function createProject(page: Page, workspace: string) {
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
  return /\/p\/([^/?]+)/.exec(page.url())![1]!;
}

// The app's emails land in the stack's Mailpit (compose.yaml), so tests follow the same links a person clicks.
const mailpit = process.env.KUPRO_MAILPIT_URL ?? 'http://localhost:8025';

/** The first match of `pattern` in the newest email to `to` whose subject contains `subject`. */
export async function linkIn(request: APIRequestContext, to: string, subject: string, pattern: RegExp, timeout = 15_000) {
  let found: string | undefined;
  await expect(async () => {
    const search = await (await request.get(`${mailpit}/api/v1/search?query=${encodeURIComponent(`to:"${to}"`)}`)).json();
    const message = (search.messages as { ID: string; Subject: string }[]).find((m) => m.Subject.includes(subject));
    expect(message, `an email to ${to} about "${subject}"`).toBeDefined();
    const text: string = (await (await request.get(`${mailpit}/api/v1/message/${message!.ID}`)).json()).Text;
    found = pattern.exec(text)?.[0];
    expect(found).toBeDefined();
  }).toPass({ timeout });
  return found!;
}

/**
 * The realm's dev operator (kupro-users-0.json, task 040) signed in on `/operator`, in a browser context of their own.
 * Close the page's context when done.
 */
export async function signInAsOperator(browser: Browser) {
  const context = await browser.newContext({ storageState: { cookies: [], origins: [] } });
  const page = await context.newPage();
  await page.goto('/operator', { waitUntil: 'commit' });
  await page.getByRole('textbox', { name: 'Email' }).fill(process.env.KUPRO_OPERATOR ?? 'operator@kupro.local');
  await page.getByRole('textbox', { name: 'Password' }).fill(process.env.KUPRO_OPERATOR_PASSWORD ?? 'operator');
  await page.getByRole('button', { name: /sign in/i }).click();
  await expect(page.getByRole('heading', { name: 'Waitlist' })).toBeVisible();
  return page;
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

type RecordingProbe = { __recorded: number[] };

/**
 * Counts the milliseconds of audio each of the app's recorders captures, one entry per recorder (task 036). Install it
 * before the page loads. The Talk button shows "listening" before the microphone and the audio worklet are ready, so
 * a fixed wait can send too little audio, which is then dropped as nothing heard.
 */
export async function probeRecordedAudio(page: Page) {
  await page.addInitScript(() => {
    const probe = window as unknown as RecordingProbe;
    probe.__recorded = [];
    const Base = window.AudioWorkletNode;
    window.AudioWorkletNode = class extends Base {
      constructor(context: BaseAudioContext, name: string, options?: AudioWorkletNodeOptions) {
        super(context, name, options);
        const index = probe.__recorded.push(0) - 1;
        // Beside the app's onmessage, which starts the port.
        this.port.addEventListener('message', (e: MessageEvent<Float32Array>) => {
          probe.__recorded[index]! += (e.data.length / context.sampleRate) * 1000;
        });
      }
    };
  });
}

/** Starts talking with `start`, then waits until the new recording holds more than the app's 0.4 s minimum. */
export async function talkLongEnough(page: Page, start: () => Promise<unknown>) {
  const next = await page.evaluate(() => (window as unknown as RecordingProbe).__recorded.length);
  await start();
  await expect
    .poll(() => page.evaluate((i) => (window as unknown as RecordingProbe).__recorded[i] ?? 0, next), { message: 'audio recorded' })
    .toBeGreaterThanOrEqual(600);
}
