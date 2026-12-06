import { expect, test } from './fixtures';
import { createProject, linkIn, probeRecordedAudio, signInAsOperator, talkLongEnough } from './helpers';

// Task 043 on the beta stack (compose.beta.yaml): private beta, metered AI through fake-ai.ts, and one hour a seat
// at €1, so the typed sentence "… a million tokens" uses up a new workspace's month. Chromium's fake microphone
// (the beta project in playwright.config.ts) stands in for speech; the stand-in hears "is the coffee ready".
test('run out of AI hours, ask, the first ask is granted at once, the operator grants the next, the microphone works again', { tag: ['@flow:ai-hours'] }, async ({ page, request, browser }) => {
  test.setTimeout(120_000);
  await probeRecordedAudio(page);

  // In the beta a workspace needs an invite: the operator invites an email, and the link binds to whoever opens it.
  const email = `ai-hours-${Date.now()}@e2e.kupro`;
  const op = await signInAsOperator(browser);
  await op.getByRole('button', { name: 'Invite an email…' }).click();
  const inviteDialog = op.getByRole('dialog', { name: 'Invite an email' });
  await inviteDialog.getByLabel('Email').fill(email);
  await inviteDialog.getByRole('button', { name: 'Send invite' }).click();
  await expect(op.getByText(`Invite sent to ${email}`)).toBeVisible();

  // An invite to an email (not a waitlist entry) goes out in Danish.
  const invite = new URL(await linkIn(request, email, 'Din plads i Kupros beta', /https?:\/\/\S+\/beta\/invite\?token=\S+/));
  await page.goto(invite.pathname + invite.search);
  const name = `AI hours ${crypto.randomUUID().slice(0, 8)}`;
  await page.getByLabel('Workspace name').fill(name);
  await page.getByRole('button', { name: 'Create workspace' }).click();
  await expect(page).toHaveURL(/\/w\/[^/]+\//);
  await createProject(page, new URL(page.url()).pathname.split('/')[2]!);

  await page.getByRole('button', { name: 'Start meeting' }).click();
  const meeting = page.getByRole('complementary', { name: 'Meeting' });
  const mic = meeting.getByRole('button', { name: 'Listen with microphone' });
  await expect(mic).toBeEnabled();
  const useUpTheHours = async () => {
    await meeting.getByLabel('What was said').fill('That took a million tokens.');
    await meeting.getByRole('button', { name: 'Send' }).click();
    await expect(meeting.getByText(/The meeting hours are used up/)).toBeVisible();
    await expect(mic).toBeDisabled();
  };

  const talk = page.locator('header').getByRole('button', { name: /^(Talk to Kupro|Listening|Working out)/ });
  const card = page.getByRole('dialog', { name: 'Talk' });
  /** The Talk button from the keyboard: Enter starts listening, Enter again sends. */
  const talkOnce = async () => {
    await talk.focus();
    await talkLongEnough(page, () => page.keyboard.press('Enter'));
    await page.keyboard.press('Enter');
  };
  const microphoneWorks = async () => {
    await talkOnce();
    await expect(card).toContainText('“is the coffee ready”');
    await card.getByRole('button', { name: 'Close' }).click();
    await expect(card).toBeHidden();
  };

  // The first time: asked from the meeting panel, and the workspace's first request is granted at once.
  await useUpTheHours();
  await meeting.getByRole('button', { name: 'Ask Kupro for more hours' }).click();
  await expect(page.getByText('Kupro added 1 hour at once: this was your first request.')).toBeVisible();
  await expect(meeting).toContainText('(+ 1 from Kupro)');
  await expect(mic).toBeEnabled();
  await microphoneWorks();

  // The second time: voice says the hours are used up and asks from there; the request waits for the operator.
  await useUpTheHours();
  await talkOnce();
  await expect(card).toContainText('This month’s AI hours are used up');
  await card.getByRole('button', { name: 'Ask Kupro for more hours' }).click();
  await expect(card.getByTestId('hours-asked')).toContainText("We'll reply by email.");

  await op.getByRole('navigation', { name: 'Kupro operator' }).getByRole('button', { name: 'Hours requests' }).click();
  await op.getByTestId('hours-request').filter({ hasText: name }).click();
  const detail = op.getByTestId('hours-detail');
  await expect(detail).toContainText("the workspace's first request");
  await detail.getByRole('button', { name: /^\+100 %/ }).click();
  await expect(op.getByText(`1 hour added to ${name}.`, { exact: false })).toBeVisible();
  await op.context().close();

  // The grant is in this month's budget: the microphone works again.
  await card.getByRole('button', { name: 'Close' }).click();
  await microphoneWorks();
  await expect(mic).toBeEnabled();
  await page.reload();
  await expect(meeting).toContainText('(+ 2 from Kupro)');
  await expect(mic).toBeEnabled();
});
