import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from './fixtures';
import { bearerOf } from './helpers';

// Task 036's acceptance criterion: release to card within 3 s (p50) on Scaleway's defaults. Not a CI test: it calls the
// real models. scripts/voice-latency.ps1 makes the clips, starts the stack and runs it (voice-latency.config.ts).
type Clip = { file: string; lang: 'en' | 'da'; said: string };
type Reading = { kind: string; text: string; extractor: string };
type Run = { lang: string; said: string; heard: string; kind: string; extractor: string; status: number; apiMs: number; cardMs: number | null };
type Probe = { __clip: string; __ended: boolean; __released: number; __card: number | null };

const dir = process.env.KUPRO_VOICE_CLIPS!;
const repeats = Number(process.env.KUPRO_VOICE_REPEATS ?? 3);
const clips = JSON.parse(readFileSync(join(dir, 'clips.json'), 'utf8').replace(/^\uFEFF/, '')) as Clip[];
const titles = ['Fix the login error', 'Export issues to CSV', 'Dark mode in the mobile app', 'Onboarding guide'];

// One test per language, side by side: each has its own user and workspace.
for (const lang of ['en', 'da'] as const) test(`release to card (${lang})`, async ({ page }) => {
  test.setTimeout(60_000 + clips.length * repeats * 15_000);

  // The microphone is the clip, played once in real time when the app opens it: the app's own recorder does the rest.
  await page.addInitScript(() => {
    const probe = window as unknown as Probe;
    let last: AudioContext | undefined;
    navigator.mediaDevices.getUserMedia = async () => {
      void last?.close();
      const context = (last = new AudioContext());
      const bytes = Uint8Array.from(atob(probe.__clip), (c) => c.charCodeAt(0));
      const source = context.createBufferSource();
      source.buffer = await context.decodeAudioData(bytes.buffer);
      const out = context.createMediaStreamDestination();
      source.connect(out);
      source.onended = () => (probe.__ended = true);
      // The recorder connects its worklet just after this returns.
      source.start(context.currentTime + 0.3);
      return out.stream;
    };
    addEventListener('keyup', (e) => e.code === 'Space' && !probe.__released && (probe.__released = performance.now()), true);
    new MutationObserver(() => {
      if (!probe.__released || probe.__card !== null) return;
      const apply = [...document.querySelectorAll('[role="dialog"] button')].some((b) => /^(Apply|Udfør) \d/.test(b.textContent ?? ''));
      if (!apply) return;
      probe.__card = 0;
      requestAnimationFrame(() => (probe.__card = performance.now()));
    }).observe(document, { subtree: true, childList: true, characterData: true });
  });

  await page.goto('/');
  const headers = { authorization: await bearerOf(page) };
  const send = async (method: 'post' | 'patch', path: string, data?: object) => {
    const response = await page.request[method](`/api/v1/${path}`, { headers, data });
    expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return (await response.json()) as { id: string };
  };

  const workspace = `voice-${lang}-${Date.now()}`;
  await send('post', 'workspaces', { name: 'Voice latency', slug: workspace });
  await send('post', `workspaces/${workspace}/projects`, { key: 'KUP', name: 'Kupro' });
  for (let i = 0; i < 15; i++) await send('post', `workspaces/${workspace}/issues`, { project: 'KUP', title: titles[i] ?? `Task ${i + 1}` });
  const day = (offset: number) => new Date(Date.now() + offset * 86_400_000).toISOString().slice(0, 10);
  const current = await send('post', `workspaces/${workspace}/sprints`, { project: 'KUP', name: 'Sprint 1', startDate: day(0), endDate: day(13) });
  await send('post', `workspaces/${workspace}/sprints/${current.id}/start`);
  await send('post', `workspaces/${workspace}/sprints`, { project: 'KUP', name: 'Sprint 2', startDate: day(14), endDate: day(27) });

  const runs: Run[] = [];
  await send('patch', 'me', { locale: lang });
  await page.goto(`/w/${workspace}/p/KUP`);
  await expect(page.getByText('KUP-12', { exact: true })).toBeVisible();
  for (let n = 0; n < repeats; n++) {
    for (const clip of clips.filter((c) => c.lang === lang)) {
      await page.evaluate((audio) => {
        Object.assign(window as unknown as Probe, { __clip: audio, __ended: false, __released: 0, __card: null });
      }, readFileSync(join(dir, clip.file)).toString('base64'));
      const answered = page.waitForResponse((r) => r.url().includes('/voice/interpret/audio'));
      await page.keyboard.down('Control');
      await page.keyboard.down('Space');
      await page.waitForFunction(() => (window as unknown as Probe).__ended);
      await page.keyboard.up('Space');
      await page.keyboard.up('Control');
      const response = await answered;
      await response.finished();
      const reading = response.ok() ? ((await response.json()) as Reading) : null;
      // Only a proposed change shows Apply; anything else is a miss, reported as such.
      if (reading?.kind === 'operations') await page.waitForFunction(() => !!(window as unknown as Probe).__card);
      const cardMs = await page.evaluate(() => {
        const { __card, __released } = window as unknown as Probe;
        return __card ? Math.round(__card - __released) : null;
      });
      runs.push({
        lang,
        said: clip.said,
        heard: reading?.text ?? '',
        kind: reading?.kind ?? 'error',
        extractor: reading?.extractor ?? '',
        status: response.status(),
        apiMs: Math.round(response.request().timing().responseEnd),
        cardMs,
      });
      console.log(JSON.stringify(runs.at(-1)));
      await page.keyboard.press('Escape');
      await page.waitForTimeout(300);
    }
  }
  writeFileSync(join(dir, `runs-${lang}.json`), JSON.stringify(runs, null, 2));
});
