import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { bearerOf, probeRecordedAudio, signInToProject, talkLongEnough } from './helpers';

// Task 036 on a 360 px touch phone (the mobile project). The stack has no speech model, so talking ends in "Voice isn't
// set up" and what was said is typed into the sheet's fallback field: the same reading as speech, by keyword.

/** The thumb button by any of its three names (idle, listening, thinking). */
const talkButton = (page: Page) => page.getByRole('button', { name: /^(Talk to Kupro|Listening|Working out)/ });

/** Tap to latch the microphone, let the fake microphone record a moment, tap to send. */
async function talk(page: Page) {
  const button = talkButton(page);
  // An utterance shorter than 0.4 s is dropped as nothing heard.
  await talkLongEnough(page, () => button.tap());
  await expect(button).toHaveAttribute('aria-pressed', 'true');
  await button.tap();
}

test('voice on a 360 px phone: thumb button, bottom sheet, apply, undo, open, dictate', { tag: ['@flow:voice-phone'] }, async ({ page }) => {
  await probeRecordedAudio(page);
  const { workspace, project } = await signInToProject(page);
  const authorization = await bearerOf(page);
  const created = await page.request.post(`/api/v1/workspaces/${workspace}/issues`, {
    headers: { authorization },
    data: { project, title: `E2E voice ${Date.now()}` },
  });
  expect(created.ok()).toBe(true);
  const { key } = (await created.json()) as { key: string };
  const stateOf = async () =>
    ((await (await page.request.get(`/api/v1/workspaces/${workspace}/issues/${key}`, { headers: { authorization } })).json()) as { state: string }).state;
  const before = await stateOf();

  try {
    // The person picks the thumb button in profile settings, on the phone. The radio shows the saved setting, so it
    // flips once the save returns.
    await page.goto(`/w/${workspace}/settings/voice`);
    const thumb = page.getByRole('radio', { name: 'Large round button within thumb reach' });
    await thumb.tap();
    await expect(thumb).toBeChecked();

    await page.goto(`/w/${workspace}/p/${project}`);
    await expect(page.getByText(key)).toBeVisible();

    // Nothing is wider than the phone: an overflowing top bar widens the layout viewport and pushes the fixed thumb
    // button off screen.
    const viewport = page.viewportSize()!;
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(viewport.width);
    const button = talkButton(page);
    // Until the profile loads, the small top bar button (same name) shows; wait for the round one.
    await expect.poll(async () => (await button.boundingBox())?.height ?? 0).toBeGreaterThanOrEqual(48);
    const box = (await button.boundingBox())!;
    expect(box.x + box.width).toBeLessThanOrEqual(viewport.width);
    expect(box.y + box.height).toBeLessThanOrEqual(viewport.height);
    expect(Math.min(box.width, box.height)).toBeGreaterThanOrEqual(48);

    // Talk: the state is announced, not only coloured. No speech model here, so the sheet says so and offers typing.
    const live = page.locator('[role="status"][aria-live="polite"].sr-only');
    await talkLongEnough(page, () => button.tap());
    await expect(button).toHaveAttribute('aria-pressed', 'true');
    await expect(live).toHaveText('Listening…');
    await button.tap();
    const sheet = page.getByRole('dialog', { name: 'Talk' });
    await expect(sheet.getByRole('alert')).toContainText('Voice isn’t set up on this server');
    await expect(live).toHaveText('Voice isn’t set up on this server');
    await expect(button).toHaveAttribute('aria-pressed', 'false');

    // A bottom sheet, full width, on screen.
    const sheetBox = (await sheet.boundingBox())!;
    expect(sheetBox.width).toBe(viewport.width);
    expect(Math.round(sheetBox.y + sheetBox.height)).toBe(viewport.height);

    // An operation: the diff, one tap applies, the toast undoes.
    await sheet.getByLabel('Or type it').fill(`move ${key} to in progress`);
    await sheet.getByRole('button', { name: 'Send' }).tap();
    await expect(sheet).toContainText(`move ${key} to in progress`);
    await expect(sheet).toContainText('In Progress');
    await sheet.getByRole('button', { name: 'Apply 1 change' }).tap();
    await expect(sheet).toBeHidden();
    await expect(live).toHaveText(`Changed ${key}`);
    await expect.poll(stateOf).toBe('inProgress');
    await page.getByRole('button', { name: 'Undo' }).tap();
    await expect(page.getByText('Undone')).toBeVisible();
    await expect.poll(stateOf).toBe(before);

    // A mistaken utterance costs one tap to dismiss.
    await talk(page);
    await expect(sheet.getByRole('alert')).toBeVisible();
    await sheet.getByRole('button', { name: 'Close' }).tap();
    await expect(sheet).toBeHidden();

    // Navigation: "open KUP-12" opens the issue, which fits the phone.
    await talk(page);
    await sheet.getByLabel('Or type it').fill(`open ${key}`);
    await sheet.getByRole('button', { name: 'Send' }).tap();
    await expect(page).toHaveURL(new RegExp(`issue=${key}`));
    await expect(live).toHaveText(`Opened ${key}`);
    const panel = page.getByRole('complementary');
    await expect(panel.getByLabel('Title')).toHaveValue(/^E2E voice/);
    expect((await panel.boundingBox())!.width).toBeLessThanOrEqual(viewport.width);

    // Dictation goes into the focused comment field at the cursor, and "Tidy up?" is a suggestion. Only the speech model
    // is stood in for: the route answers as transcription would; the rest is the app.
    await page.route('**/voice/transcribe**', (route) =>
      route.fulfill({ json: { text: 'looks good shipping it tomorow', tidied: 'Looks good, shipping it tomorrow.' } }),
    );
    await panel.getByRole('tab', { name: 'Activity' }).tap();
    const comment = panel.getByRole('region', { name: 'Activity' }).getByLabel('Comment');
    await comment.fill('Note:');
    await comment.focus();
    await talkLongEnough(page, () => button.tap());
    await expect(live).toHaveText('Listening. Your words go into the field.');
    await button.tap();
    await expect(comment).toHaveValue('Note: looks good shipping it tomorow');
    await expect(sheet).toContainText('Tidy up?');
    await sheet.getByRole('button', { name: 'Use tidied text' }).tap();
    await expect(comment).toHaveValue('Note: Looks good, shipping it tomorrow.');
    await expect(comment).toBeFocused();
  } finally {
    await page.request.patch('/api/v1/me', { headers: { authorization }, data: { voiceButton: 'topBar' } });
  }
});
