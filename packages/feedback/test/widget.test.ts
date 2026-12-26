import { createFeedback, type Feedback } from '../src/index';
import { capture } from '../src/capture';
import type { Screenshot } from '../src/screenshot';

vi.mock('../src/capture', () => ({
  capture: vi.fn(async () => ({ contentType: 'image/jpeg', masked: 'TUFTS0VE', raw: 'UkFX', width: 1280, height: 800 })),
}));

const ENDPOINT = 'https://kupro.test/api/v1/feedback';
const KEY = 'kfb_pub_abcdefghijklmnopqrstuvwx';

type Call = { url: string; init?: RequestInit };

function mockFetch(appearance: object | number = {}, report: { status: number; body?: object } = { status: 201, body: { reference: 'WEB-12' } }) {
  const calls: Call[] = [];
  window.fetch = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    calls.push({ url, init });
    if (url.includes('/config')) {
      return typeof appearance === 'number'
        ? new Response('', { status: appearance })
        : Response.json({ trigger: 'floating', position: 'bottomRight', buttonText: null, accent: null, ...appearance });
    }
    if (url === ENDPOINT) return Response.json(report.body ?? {}, { status: report.status });
    return new Response('{}', { status: 200 });
  }) as unknown as typeof fetch;
  return calls;
}

const shadow = () => document.querySelector('[data-kupro-feedback]')!.shadowRoot!;
const $ = <T extends Element = HTMLElement>(testid: string) => shadow().querySelector<T>(`[data-testid=${testid}]`);

describe('the widget', () => {
  let feedback: Feedback | undefined;
  const fetchBefore = window.fetch;

  afterEach(() => {
    feedback?.destroy();
    feedback = undefined;
    window.fetch = fetchBefore;
    document.body.innerHTML = '';
  });

  it('keeps the keys pressed in the dialog, and Enter on its button, from the page\'s shortcuts', async () => {
    mockFetch();
    const keys: string[] = [];
    const listen = (e: KeyboardEvent) => keys.push(e.key);
    window.addEventListener('keydown', listen);
    feedback = createFeedback({ endpoint: ENDPOINT, locale: 'en' });
    await feedback.ready;
    const press = (el: Element, key: string, init: KeyboardEventInit = {}) =>
      el.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, composed: true, ...init }));

    const fab = $('feedback-open')!;
    press(fab, 'Enter');
    press(fab, ' ');
    expect(keys).toEqual([]);
    // Any other key on the button is still the page's.
    press(fab, 'c');
    press(fab, ' ', { ctrlKey: true });
    expect(keys).toEqual(['c', ' ']);

    fab.click();
    await vi.waitFor(() => expect($('feedback-dialog')).not.toBeNull());
    press($('feedback-text')!, 'c');
    press($('feedback-text')!, 'k', { ctrlKey: true });
    expect(keys).toEqual(['c', ' ']);
    press($('feedback-text')!, 'Escape');
    expect($('feedback-dialog')).toBeNull();
    expect(keys).toEqual(['c', ' ']);
    window.removeEventListener('keydown', listen);
  });

  it('logs a request by the host\'s own pattern, and none of the path when that fails', async () => {
    const calls = mockFetch();
    let broken = false;
    feedback = createFeedback({
      endpoint: ENDPOINT,
      locale: 'en',
      requestPattern: (path) => {
        if (broken) throw new Error('no');
        return path.replace(/^\/teams\/[^/]+/, '/teams/:team');
      },
    });
    await feedback.ready;
    await window.fetch('/teams/acme/issues/WEB-12');
    broken = true;
    await window.fetch('/teams/acme/issues/WEB-13');

    $('feedback-open')!.click();
    await vi.waitFor(() => expect($('feedback-dialog')).not.toBeNull());
    $<HTMLTextAreaElement>('feedback-text')!.value = 'Slow';
    $('feedback-send')!.click();
    await vi.waitFor(() => expect($('feedback-toast')).not.toBeNull());
    const body = calls.find((c) => c.url === ENDPOINT)!.init!.body as string;
    expect(body).toContain('GET /teams/:team/issues/:key 200');
    expect(body).not.toContain('acme');
  });

  it('reads its button from the key, then files a report with the mark, the screenshot and the key', async () => {
    const calls = mockFetch({ position: 'bottomLeft', buttonText: 'Report a bug', accent: '#7a2c5e' });
    document.body.innerHTML = `<button data-testid="board">Board</button>`;
    const sent = vi.fn();
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY, locale: 'en', reporter: () => ({ ref: 'u-1', name: 'Mette' }), onSent: sent });
    await feedback.ready;

    expect(calls[0]!.url).toBe(`${ENDPOINT}/config?key=${KEY}`);
    const fab = $<HTMLButtonElement>('feedback-open')!;
    expect(fab.textContent).toBe('Report a bug');
    expect(fab.classList.contains('left')).toBe(true);
    expect(fab.style.getPropertyValue('--fab-bg')).toBe('#7a2c5e');

    document.querySelector<HTMLButtonElement>('[data-testid=board]')!.click();
    fab.click();
    await vi.waitFor(() => expect($('feedback-dialog')).not.toBeNull());
    expect($('feedback-dialog')!.getAttribute('aria-modal')).toBe('true');
    expect(shadow().activeElement).toBe($('feedback-text'));

    // A click on the screenshot marks the spot, as fractions of the picture.
    const frame = $('feedback-screenshot')!.querySelector('.frame')!;
    frame.getBoundingClientRect = () => ({ left: 100, top: 50, width: 400, height: 250, right: 500, bottom: 300, x: 100, y: 50, toJSON: () => ({}) });
    $('feedback-screenshot')!.dispatchEvent(new MouseEvent('click', { bubbles: true, detail: 1, clientX: 200, clientY: 175 }));
    expect($('feedback-mark')!.style.left).toBe('25%');
    expect($('feedback-mark')!.style.top).toBe('50%');

    // Send with nothing written: asked for words first.
    $('feedback-send')!.click();
    await vi.waitFor(() => expect($('feedback-error')!.hidden).toBe(false));

    $<HTMLTextAreaElement>('feedback-text')!.value = 'The board drops cards one column too far.';
    $('feedback-send')!.click();
    await vi.waitFor(() => expect($('feedback-toast')).not.toBeNull());

    const post = calls.find((c) => c.url === ENDPOINT)!;
    expect(post.init!.method).toBe('POST');
    expect((post.init!.headers as Record<string, string>)['X-Kupro-Feedback-Key']).toBe(KEY);
    const body = JSON.parse(post.init!.body as string);
    expect(body).toMatchObject({
      description: 'The board drops cards one column too far.',
      screenshot: { contentType: 'image/jpeg', masked: 'TUFTS0VE', raw: 'UkFX' },
      mark: { x: 0.25, y: 0.5 },
      reporter: { ref: 'u-1', name: 'Mette' },
      context: { route: '/' },
    });
    expect(body.actions.map((a: { label: string }) => a.label)).toContain('button (board)');
    expect(JSON.stringify(body.actions)).not.toContain('feedback-open');
    expect(JSON.parse(body.outline).tree).toContainEqual(expect.objectContaining({ id: 'board' }));
    expect($('feedback-dialog')).toBeNull();
    expect($('feedback-toast')!.textContent).toBe('Thanks, we got it. Reference WEB-12.');
    expect(sent).toHaveBeenCalledWith('WEB-12');
  });

  it('places the mark with the keyboard: Enter in the centre, arrows move it', async () => {
    const calls = mockFetch();
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY, locale: 'da' });
    await feedback.ready;
    await feedback.open();
    const shot = $('feedback-screenshot')!;
    const key = (k: string, shiftKey = false) => shot.dispatchEvent(new KeyboardEvent('keydown', { key: k, shiftKey, bubbles: true }));
    key('Enter');
    key('ArrowRight');
    key('ArrowDown', true);
    expect(shadow().querySelector('[aria-live]')!.textContent).toBe('Markeret 52 % inde, 60 % nede.');
    $<HTMLTextAreaElement>('feedback-text')!.value = 'Hej';
    $('feedback-send')!.click();
    await vi.waitFor(() => expect(calls.some((c) => c.url === ENDPOINT)).toBe(true));
    expect(JSON.parse(calls.find((c) => c.url === ENDPOINT)!.init!.body as string).mark).toEqual({ x: 0.52, y: 0.6 });
  });

  it('opens before the screenshot is drawn, and sends nothing until it can be seen', async () => {
    const calls = mockFetch();
    let drawn!: (shot: Screenshot) => void;
    vi.mocked(capture).mockImplementationOnce((_, copied) => {
      copied?.();
      return new Promise((resolve) => (drawn = resolve));
    });
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY, locale: 'en' });
    await feedback.ready;
    await feedback.open();
    expect($('feedback-capturing')!.textContent).toBe('Taking a screenshot…');
    $<HTMLTextAreaElement>('feedback-text')!.value = 'Quick';
    expect($<HTMLButtonElement>('feedback-send')!.disabled).toBe(true);
    $('feedback-text')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', ctrlKey: true, bubbles: true }));
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(calls.some((c) => c.url === ENDPOINT)).toBe(false);
    drawn({ contentType: 'image/jpeg', masked: 'TUFTS0VE', raw: 'UkFX', width: 1280, height: 800 });
    await vi.waitFor(() => expect($('feedback-screenshot')).not.toBeNull());
    $('feedback-send')!.click();
    await vi.waitFor(() => expect(calls.some((c) => c.url === ENDPOINT)).toBe(true));
    expect(JSON.parse(calls.find((c) => c.url === ENDPOINT)!.init!.body as string).screenshot.masked).toBe('TUFTS0VE');
  });

  it('says so when the screenshot fails, and sends the report without one', async () => {
    const calls = mockFetch();
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    vi.mocked(capture).mockRejectedValueOnce(new Error('no'));
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY, locale: 'en' });
    await feedback.ready;
    await feedback.open();
    await vi.waitFor(() => expect($('feedback-no-capture')).not.toBeNull());
    expect($('feedback-what')!.textContent).not.toContain('Screenshot');
    $<HTMLTextAreaElement>('feedback-text')!.value = 'Without';
    $('feedback-send')!.click();
    await vi.waitFor(() => expect(calls.some((c) => c.url === ENDPOINT)).toBe(true));
    expect(JSON.parse(calls.find((c) => c.url === ENDPOINT)!.init!.body as string).screenshot).toBeUndefined();
    warn.mockRestore();
  });

  it('sends the chosen kind and priority, and neither when they are pressed again', async () => {
    const calls = mockFetch({}, { status: 503 });
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY, locale: 'en' });
    await feedback.ready;
    await feedback.open();
    const bodies = () => calls.filter((c) => c.url === ENDPOINT).map((c) => JSON.parse(c.init!.body as string) as { kind?: string; priority?: string });
    $<HTMLTextAreaElement>('feedback-text')!.value = 'It broke';
    $('feedback-kind-idea')!.click();
    $('feedback-kind-bug')!.click();
    $('feedback-priority-high')!.click();
    expect(['bug', 'idea'].map((kind) => $(`feedback-kind-${kind}`)!.getAttribute('aria-pressed'))).toEqual(['true', 'false']);
    $('feedback-send')!.click();
    await vi.waitFor(() => expect($('feedback-error')!.hidden).toBe(false));
    expect(bodies()[0]).toMatchObject({ kind: 'bug', priority: 'high' });
    $('feedback-kind-bug')!.click();
    $('feedback-priority-high')!.click();
    $('feedback-send')!.click();
    await vi.waitFor(() => expect(bodies()).toHaveLength(2));
    expect(bodies()[1]!.kind).toBeUndefined();
    expect(bodies()[1]!.priority).toBeUndefined();
  });

  it('sends neither screenshot nor mark when "Attach screenshot" is off', async () => {
    const calls = mockFetch();
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY, trigger: 'none' });
    await feedback.ready;
    expect($('feedback-open')).toBeNull();
    await feedback.open();
    $('feedback-screenshot')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    $('feedback-attach')!.click();
    expect($('feedback-attach')!.getAttribute('aria-checked')).toBe('false');
    $<HTMLTextAreaElement>('feedback-text')!.value = 'No picture, please';
    $('feedback-send')!.click();
    await vi.waitFor(() => expect(calls.some((c) => c.url === ENDPOINT)).toBe(true));
    const body = JSON.parse(calls.find((c) => c.url === ENDPOINT)!.init!.body as string);
    expect(body.screenshot).toBeUndefined();
    expect(body.mark).toBeUndefined();
  });

  it('keeps the text and says why when the intake refuses', async () => {
    mockFetch({}, { status: 429 });
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY, locale: 'en' });
    await feedback.ready;
    await feedback.open();
    $<HTMLTextAreaElement>('feedback-text')!.value = 'Again';
    $('feedback-send')!.click();
    await vi.waitFor(() => expect($('feedback-error')!.hidden).toBe(false));
    expect($('feedback-error')!.textContent).toBe('Too many reports from here just now. Try again in an hour.');
    expect($<HTMLTextAreaElement>('feedback-text')!.value).toBe('Again');
    expect($<HTMLButtonElement>('feedback-send')!.disabled).toBe(false);
  });

  it("stays usable when the host's headers() throws, and says a refused report is not a connection problem", async () => {
    const calls = mockFetch({}, { status: 400 });
    feedback = createFeedback({
      endpoint: ENDPOINT,
      key: KEY,
      locale: 'en',
      headers: async () => {
        throw new Error('token expired');
      },
      reporter: () => ({ ref: 42 as unknown as string, email: 'mette' }),
    });
    await feedback.ready;
    await feedback.open();
    $<HTMLTextAreaElement>('feedback-text')!.value = 'Broken';
    $('feedback-send')!.click();
    await vi.waitFor(() => expect($('feedback-error')!.textContent).toBe('It wasn’t sent. Check your connection and try again.'));
    expect($<HTMLButtonElement>('feedback-send')!.disabled).toBe(false);

    feedback.destroy();
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY, locale: 'en', reporter: () => ({ ref: 42 as unknown as string, email: 'mette' }) });
    await feedback.ready;
    await feedback.open();
    $<HTMLTextAreaElement>('feedback-text')!.value = 'Broken';
    $('feedback-send')!.click();
    await vi.waitFor(() => expect($('feedback-error')!.textContent).toMatch(/^It wasn’t accepted/));
    expect(JSON.parse(calls.find((c) => c.url === ENDPOINT)!.init!.body as string).reporter).toEqual({ ref: '42' });
    $('feedback-cancel')!.click();
    expect($('feedback-dialog')).toBeNull();
  });

  it("opens again after the host's context() throws", async () => {
    mockFetch();
    feedback = createFeedback({
      endpoint: ENDPOINT,
      key: KEY,
      context: () => {
        throw new Error('not ready');
      },
    });
    await feedback.ready;
    await feedback.open();
    expect($('feedback-dialog')).not.toBeNull();
    expect($<HTMLButtonElement>('feedback-open')!.disabled).toBe(false);
  });

  it('sends the same report again under one id, and a changed one under a new id', async () => {
    const calls = mockFetch({}, { status: 503 });
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY, locale: 'en' });
    await feedback.ready;
    await feedback.open();
    const text = $<HTMLTextAreaElement>('feedback-text')!;
    const ids = () => calls.filter((c) => c.init?.method === 'POST').map((c) => (JSON.parse(c.init!.body as string) as { submissionId: string }).submissionId);
    const send = async (words: string, count: number) => {
      text.value = words;
      await vi.waitFor(() => expect($<HTMLButtonElement>('feedback-send')!.disabled).toBe(false));
      $('feedback-send')!.click();
      await vi.waitFor(() => expect(ids()).toHaveLength(count));
    };
    await send('It broke', 1);
    await send('It broke', 2);
    await send('It broke, twice', 3);
    const [first, again, changed] = ids();
    expect(first).toMatch(/^[0-9a-f-]{36}$/);
    expect(again).toBe(first);
    expect(changed).not.toBe(first);
  });

  it.each([
    ['none', 'Thanks, we got it. Reference WEB-12.'],
    ['confirm', 'Thanks, we got it. Reference WEB-12. Once your email address is confirmed, we’ll write when something happens with it.'],
    ['on', 'Thanks, we got it. Reference WEB-12. We’ll email you when something happens with it.'],
  ])('says what the reporter will hear: %s', async (updates, said) => {
    mockFetch({}, { status: 201, body: { reference: 'WEB-12', updates } });
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY, locale: 'en' });
    await feedback.ready;
    await feedback.open();
    $<HTMLTextAreaElement>('feedback-text')!.value = 'It broke';
    $('feedback-send')!.click();
    await vi.waitFor(() => expect($('feedback-toast')?.textContent).toBe(said));
  });

  it('posts to a relay exactly as given and reads its config under it', async () => {
    const calls: Call[] = [];
    window.fetch = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      calls.push({ url: String(input), init });
      return Response.json({ reference: 'WEB-3' }, { status: 201 });
    }) as unknown as typeof fetch;
    feedback = createFeedback({ endpoint: 'https://host.test/relay/', trigger: 'none' });
    await feedback.ready;
    await feedback.open();
    $<HTMLTextAreaElement>('feedback-text')!.value = 'Via the relay';
    $('feedback-send')!.click();
    await vi.waitFor(() => expect(calls.some((c) => c.init?.method === 'POST')).toBe(true));
    expect(calls.find((c) => c.init?.method === 'POST')!.url).toBe('https://host.test/relay/');
    expect(calls.find((c) => c.init?.method === 'POST')!.init!.signal).toBeInstanceOf(AbortSignal);
  });

  it("doesn't show a dialog the host closed while the screenshot was being taken", async () => {
    mockFetch();
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY });
    await feedback.ready;
    const opening = feedback.open();
    feedback.close();
    await opening;
    expect($('feedback-dialog')).toBeNull();
    await feedback.open();
    expect($('feedback-dialog')).not.toBeNull();
  });

  it('closes only the dialog of the report that was filed', async () => {
    let answer!: (r: Response) => void;
    window.fetch = vi.fn(async (input: RequestInfo | URL) =>
      String(input).includes('/config')
        ? Response.json({ trigger: 'none', position: 'bottomRight', buttonText: null, accent: null })
        : new Promise<Response>((r) => (answer = r)),
    ) as unknown as typeof fetch;
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY });
    await feedback.ready;
    await feedback.open();
    $<HTMLTextAreaElement>('feedback-text')!.value = 'First';
    $('feedback-send')!.click();
    await vi.waitFor(() => expect(answer).toBeTypeOf('function'));
    feedback.close();
    await feedback.open();
    $<HTMLTextAreaElement>('feedback-text')!.value = 'Second, still writing';
    answer(Response.json({ reference: 'WEB-1' }, { status: 201 }));
    await vi.waitFor(() => expect($('feedback-toast')).not.toBeNull());
    expect($<HTMLTextAreaElement>('feedback-text')!.value).toBe('Second, still writing');
  });

  it('keeps the mark on Ctrl+Enter from the screenshot, and shows who it is sent as', async () => {
    const calls = mockFetch();
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY, locale: 'en', reporter: () => ({ name: 'Mette', email: 'mette@havnelab.dk' }) });
    await feedback.ready;
    await feedback.open();
    expect($('feedback-what-reporter')!.textContent).toBe('Mette\nmette@havnelab.dk');
    const shot = $('feedback-screenshot')!;
    shot.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    shot.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowLeft', bubbles: true }));
    $<HTMLTextAreaElement>('feedback-text')!.value = 'Shortcut';
    shot.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', ctrlKey: true, bubbles: true }));
    await vi.waitFor(() => expect(calls.some((c) => c.url === ENDPOINT)).toBe(true));
    expect(JSON.parse(calls.find((c) => c.url === ENDPOINT)!.init!.body as string).mark).toEqual({ x: 0.48, y: 0.5 });
  });

  it('keeps one widget a page', async () => {
    mockFetch();
    const first = createFeedback({ endpoint: ENDPOINT, key: KEY });
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY });
    await Promise.all([first.ready, feedback.ready]);
    expect(document.querySelectorAll('[data-kupro-feedback]')).toHaveLength(1);
  });

  it('shows no button for a revoked key', async () => {
    mockFetch(401);
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY });
    await feedback.ready;
    expect($('feedback-open')).toBeNull();
    warn.mockRestore();
  });

  it('closes on Escape and gives focus back to the button', async () => {
    mockFetch();
    feedback = createFeedback({ endpoint: ENDPOINT, key: KEY });
    await feedback.ready;
    $('feedback-open')!.click();
    await vi.waitFor(() => expect($('feedback-dialog')).not.toBeNull());
    $('feedback-dialog')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    expect($('feedback-dialog')).toBeNull();
    expect(shadow().activeElement).toBe($('feedback-open'));
  });
});
