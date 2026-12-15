import { expect, test } from './fixtures';
import { probeRecordedAudio, signInToProject, talkLongEnough } from './helpers';

// Task 059: a command Kupro didn't understand, sent to Kupro after a yes, seen and deleted in Settings → Voice, read by an
// operator, and hidden once the Owner turns reports off. The stack has no speech model, so the command is typed into
// the card's fallback field: a typed miss gets the same offer, without audio.
test.use({
  permissions: ['microphone'],
  launchOptions: { args: ['--use-fake-ui-for-media-stream', '--use-fake-device-for-media-stream'] },
});

test('send a failed command to Kupro, delete it, an operator reads one, the Owner turns it off', { tag: ['@flow:voice-report'] }, async ({ page, browser }) => {
  await probeRecordedAudio(page);
  const { workspace } = await signInToProject(page);
  const card = page.getByRole('dialog', { name: 'Talk' });
  const said = `flurb the wibble ${Date.now()}`;

  /** Workspace settings → AI; waits until the change is saved. The worker's workspace outlives the test. */
  const setReports = async (on: boolean) => {
    await page.goto(`/w/${workspace}/settings/ai`);
    const box = page.getByTestId('voice-reports-setting').getByRole('checkbox', { name: /may send failed voice commands/ });
    await box.setChecked(on);
    await expect(box).toBeEnabled();
    await expect(box).toBeChecked({ checked: on });
  };
  // A run that failed after turning reports off left them off.
  await setReports(true);
  await page.goto(`/w/${workspace}`);

  /** Talk, then type what was said: the keyword reader understands none of it. */
  const miss = async (text: string) => {
    await talkLongEnough(page, async () => {
      await page.keyboard.down('Control');
      await page.keyboard.down('Space');
    });
    await page.keyboard.up('Space');
    await page.keyboard.up('Control');
    await card.getByLabel('Or type it').fill(text);
    await card.getByLabel('Or type it').press('Enter');
    await expect(card.getByText(`“${text}”`)).toBeVisible();
  };
  const consent = card.getByTestId('voice-report-consent');
  const send = async (note: string) => {
    await card.getByRole('button', { name: 'Send this text to Kupro' }).click();
    await expect(consent.getByRole('heading', { name: 'Send this text to Kupro?' })).toBeFocused();
    await consent.getByLabel(/What did you mean/).fill(note);
    await consent.getByRole('button', { name: 'Send', exact: true }).click();
    await expect(card).toBeHidden();
  };

  // Don't send sends nothing; the offer stays until the card closes.
  await miss(said);
  await card.getByRole('button', { name: 'Send this text to Kupro' }).click();
  await consent.getByRole('button', { name: 'Don’t send' }).click();
  await expect(card.getByRole('button', { name: 'Send this text to Kupro' })).toBeFocused();

  // Send, then find it in Settings → Voice, read it and delete it.
  await send('Move Print labels to the next sprint');
  await page.getByRole('button', { name: 'See what you sent' }).click();
  await expect(page).toHaveURL(new RegExp(`/w/${workspace}/settings/voice`));
  const mine = page.getByTestId('voice-report-mine').filter({ hasText: 'Not understood' }).first();
  await mine.getByRole('button', { name: 'Show' }).click();
  await expect(mine).toContainText(`“${said}”`);
  await expect(mine).toContainText('Move Print labels to the next sprint');
  await mine.getByRole('button', { name: 'Delete' }).click();
  await mine.getByRole('alertdialog').getByRole('button', { name: 'Delete' }).click();
  await expect(page.getByText('Deleted: the recording and the text are gone.')).toBeVisible();

  // One more, for the operator.
  const forOperator = `blorp the snark ${Date.now()}`;
  await page.goto(`/w/${workspace}`);
  await miss(forOperator);
  await send('');

  const operatorContext = await browser.newContext({ storageState: { cookies: [], origins: [] }, ignoreHTTPSErrors: true });
  const operator = await operatorContext.newPage();
  await operator.goto('/operator?view=voiceReports', { waitUntil: 'commit' });
  await operator.getByRole('textbox', { name: 'Email' }).fill(process.env.KUPRO_OPERATOR ?? 'operator@kupro.local');
  await operator.getByRole('textbox', { name: 'Password' }).fill(process.env.KUPRO_OPERATOR_PASSWORD ?? 'operator');
  await operator.getByRole('button', { name: /sign in/i }).click();
  await expect(operator.getByRole('heading', { name: 'Voice reports' })).toBeVisible();
  // Newest isn't first (the one deleted soonest is): open each new typed one until it is ours.
  const rows = operator.getByTestId('voice-report-row').filter({ hasText: 'Text only' });
  await expect(rows.first()).toBeVisible();
  let found = false;
  for (let i = 0; i < (await rows.count()) && !found; i++) {
    await rows.nth(i).click();
    // isVisible() doesn't wait, and the report loads after the click.
    found = await expect(operator.getByText(`“${forOperator}”`))
      .toBeVisible({ timeout: 3000 })
      .then(() => true, () => false);
  }
  expect(found).toBe(true);
  // Neither the sender nor the workspace is shown.
  await expect(operator.getByRole('main')).not.toContainText(workspace);
  await operatorContext.close();

  // The Owner turns reports off: no offer any more.
  try {
    await setReports(false);
    await expect(page.getByText(/Voice reports are off in/)).toBeVisible();
    await page.goto(`/w/${workspace}`);
    await miss(`zorp ${Date.now()}`);
    await expect(card.getByTestId('voice-report-offer')).toHaveCount(0);
  } finally {
    await setReports(true);
  }
});
