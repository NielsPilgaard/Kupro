import { expect, test } from './fixtures';
import { bearerOf, probeRecordedAudio, signInToProject, talkLongEnough } from './helpers';

// Task 036 with the keyboard only, checked as a screen reader hears it: the live region and the button's pressed state.
// Chromium's fake microphone stands in for speech; the stack has no speech model, so what was said is typed into the
// card's fallback field, which is read the same way by keyword.
test.use({
  permissions: ['microphone'],
  launchOptions: { args: ['--use-fake-ui-for-media-stream', '--use-fake-device-for-media-stream'] },
});

test('voice with the keyboard: hold Ctrl+Space, type instead, Enter applies, Escape closes', { tag: ['@flow:voice'] }, async ({ page }) => {
  await probeRecordedAudio(page);
  const { workspace, project } = await signInToProject(page);
  const authorization = await bearerOf(page);
  const created = await page.request.post(`/api/v1/workspaces/${workspace}/issues`, {
    headers: { authorization },
    data: { project, title: `E2E voice keys ${Date.now()}` },
  });
  expect(created.ok()).toBe(true);
  const { key } = (await created.json()) as { key: string };
  const stateOf = async () =>
    ((await (await page.request.get(`/api/v1/workspaces/${workspace}/issues/${key}`, { headers: { authorization } })).json()) as { state: string }).state;
  const before = await stateOf();
  // Seeded straight after sign-in, possibly before the realtime connection joined: load the list afresh.
  await page.reload();
  await expect(page.getByText(key)).toBeVisible();

  const live = page.locator('[role="status"][aria-live="polite"].sr-only');
  const talk = page.locator('header').getByRole('button', { name: /^(Talk to Kupro|Listening|Working out)/ });
  const card = page.getByRole('dialog', { name: 'Talk' });

  // Hold Ctrl+Space to talk, let go to send. An utterance shorter than 0.4 s is dropped, so hold a moment.
  await talkLongEnough(page, async () => {
    await page.keyboard.down('Control');
    await page.keyboard.down('Space');
  });
  await expect(talk).toHaveAttribute('aria-pressed', 'true');
  await expect(live).toHaveText('Listening…');
  await page.keyboard.up('Space');
  await page.keyboard.up('Control');

  // No speech model: the card says why, and focus goes to the field for typing instead.
  await expect(card.getByRole('alert')).toContainText('Voice isn’t set up on this server');
  await expect(live).toHaveText('Voice isn’t set up on this server');
  await expect(talk).toHaveAttribute('aria-pressed', 'false');
  await expect(card.getByLabel('Or type it')).toBeFocused();

  // Enter sends; the Apply button has focus, so Enter applies.
  await page.keyboard.type(`move ${key} to in progress`);
  await page.keyboard.press('Enter');
  const apply = card.getByRole('button', { name: 'Apply 1 change' });
  await expect(apply).toBeFocused();
  await expect(card).toContainText('In Progress');
  await page.keyboard.press('Enter');
  await expect(card).toBeHidden();
  await expect(live).toHaveText(`Changed ${key}`);
  await expect.poll(stateOf).toBe('inProgress');
  await page.getByRole('button', { name: 'Undo' }).click();
  await expect.poll(stateOf).toBe(before);

  // The Talk button from the keyboard: Enter starts listening, Enter again sends. Escape closes the card.
  await talk.focus();
  await talkLongEnough(page, () => page.keyboard.press('Enter'));
  await expect(talk).toHaveAttribute('aria-pressed', 'true');
  await page.keyboard.press('Enter');
  await expect(card.getByLabel('Or type it')).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(card).toBeHidden();

  // A rename (task 057): the old title struck through, the new one edited on the card, Enter applies.
  const titleOf = async () =>
    ((await (await page.request.get(`/api/v1/workspaces/${workspace}/issues/${key}`, { headers: { authorization } })).json()) as { title: string }).title;
  const oldTitle = await titleOf();
  await talkLongEnough(page, async () => {
    await page.keyboard.down('Control');
    await page.keyboard.down('Space');
  });
  await page.keyboard.up('Space');
  await page.keyboard.up('Control');
  await expect(card.getByLabel('Or type it')).toBeFocused();
  await page.keyboard.type(`rename ${key} to Move invoces to the archive`);
  await page.keyboard.press('Enter');
  await expect(card.getByText(oldTitle, { exact: true })).toBeVisible();
  const newTitle = card.getByLabel('New title');
  await expect(newTitle).toHaveValue('Move invoces to the archive');
  await newTitle.fill('Move invoices to the archive');
  await newTitle.press('Enter');
  await expect(card).toBeHidden();
  await expect.poll(titleOf).toBe('Move invoices to the archive');
  await page.getByRole('button', { name: 'Undo' }).click();
  await expect.poll(titleOf).toBe(oldTitle);

  // A new sprint (task 048 D9) for the project on screen: always waits for a tap; Undo deletes it.
  const sprintNames = async () =>
    ((await (await page.request.get(`/api/v1/workspaces/${workspace}/sprints?project=${project}`, { headers: { authorization } })).json()) as {
      name: string;
    }[]).map((s) => s.name);
  await talkLongEnough(page, async () => {
    await page.keyboard.down('Control');
    await page.keyboard.down('Space');
  });
  await page.keyboard.up('Space');
  await page.keyboard.up('Control');
  await expect(card.getByLabel('Or type it')).toBeFocused();
  await page.keyboard.type('new sprint for 2027');
  await page.keyboard.press('Enter');
  await expect(card.getByText('New sprints always ask first')).toBeVisible();
  await expect(card.getByText('Sprint 1', { exact: true })).toBeVisible();
  await card.getByRole('button', { name: /^Apply/ }).click();
  await expect(card).toBeHidden();
  await expect.poll(sprintNames).toEqual(['Sprint 1']);
  await page.getByRole('button', { name: 'Undo' }).click();
  await expect.poll(sprintNames).toEqual([]);

  // Navigation from the keyboard.
  await talkLongEnough(page, async () => {
    await page.keyboard.down('Control');
    await page.keyboard.down('Space');
  });
  await page.keyboard.up('Space');
  await page.keyboard.up('Control');
  await expect(card.getByLabel('Or type it')).toBeFocused();
  await page.keyboard.type(`open ${key}`);
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(new RegExp(`issue=${key}`));
  await expect(live).toHaveText(`Opened ${key}`);
  await expect(page.getByRole('complementary').getByLabel('Title')).toHaveValue(/^E2E voice keys/);

  // A page, asked for as a question (task 048 D7).
  await talkLongEnough(page, async () => {
    await page.keyboard.down('Control');
    await page.keyboard.down('Space');
  });
  await page.keyboard.up('Space');
  await page.keyboard.up('Control');
  await expect(card.getByLabel('Or type it')).toBeFocused();
  await page.keyboard.type('how do I add someone to the workspace?');
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(new RegExp(`/w/${workspace}/members`));
  await expect(live).toHaveText('Opened Members');
});
