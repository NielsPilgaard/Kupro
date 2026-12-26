import { ActionLog, MAX_ACTIONS, breakpoint, clickLabel, errorLabel, record } from '../src/actions';
import { requestPattern } from '../src/paths';

describe('the action log', () => {
  afterEach(() => {
    document.body.innerHTML = '';
  });

  it('keeps the last 100 entries, oldest first', () => {
    const log = new ActionLog();
    for (let i = 0; i < 130; i++) log.add('click', `button ${i}`);
    const list = log.list();
    expect(list).toHaveLength(MAX_ACTIONS);
    expect(list[0]!.label).toBe('button 30');
    expect(list.at(-1)!.label).toBe('button 129');
  });

  it('cuts a label at 300 characters', () => {
    const log = new ActionLog();
    log.add('error', 'x'.repeat(1000));
    expect(log.list()[0]!.label).toHaveLength(300);
  });

  it('names a click by test id, aria-label or role and text', () => {
    document.body.innerHTML = `
      <button data-testid="save">Save changes</button>
      <button aria-label="Close panel"><svg></svg></button>
      <a href="/x"><span id="inner">Open the board</span></a>`;
    expect(clickLabel(document.querySelector('[data-testid=save]')!)).toBe('button (save)');
    expect(clickLabel(document.querySelector('[aria-label]')!)).toBe('button "Close panel"');
    expect(clickLabel(document.getElementById('inner')!)).toBe('link "Open the board"');
  });

  it('names a field by its label, never by its value', () => {
    document.body.innerHTML = `<label for="e">Email</label><input id="e" type="email" value="mette@havnelab.dk">
      <textarea aria-label="Comment">My CPR is 010203-1234</textarea>`;
    const email = clickLabel(document.getElementById('e')!);
    const comment = clickLabel(document.querySelector('textarea')!);
    expect(email).toBe('input[email] "Email"');
    expect(comment).toBe('textarea "Comment"');
    expect(`${email} ${comment}`).not.toMatch(/mette|010203/);
  });

  it('names an editor, never what was typed in it, also on a click on its text', () => {
    document.body.innerHTML = `<div contenteditable="true" aria-label="Description"><p id="typed">Mette's CPR 010203-1234</p></div>`;
    expect(clickLabel(document.getElementById('typed')!)).toBe('editor "Description"');
  });

  it("leaves [data-sensitive] parts out of a control's name", () => {
    document.body.innerHTML = `<button id="b">Message <span data-sensitive>Anna Hansen</span></button>`;
    expect(clickLabel(document.getElementById('b')!)).toBe('button "Message"');
  });

  it('records nothing inside [data-sensitive]', () => {
    document.body.innerHTML = `<div data-sensitive><button data-testid="pupil">Anna Hansen</button></div>`;
    expect(clickLabel(document.querySelector('button')!)).toBeNull();
  });

  it('records what is marked data-sensitive="false" inside a sensitive page', () => {
    document.body.innerHTML = `<div data-sensitive><nav data-sensitive="false"><button id="ok">Save <i data-sensitive>Anna</i></button></nav>
      <button aria-label="Anna"><i id="icon" data-sensitive="false"></i></button></div>`;
    expect(clickLabel(document.getElementById('ok')!)).toBe('button "Save"');
    expect(clickLabel(document.getElementById('icon')!)).toBeNull();
  });

  it('records clicks, routes, requests and errors, and stops cleanly', async () => {
    document.body.innerHTML = `<input id="name" aria-label="Name"><div data-sensitive><button id="s">Anna</button></div>
      <button data-testid="go">Go</button>`;
    const fetchMock = vi.fn(async () => new Response('{}', { status: 404, headers: { 'x-correlation-id': 'abc123' } }));
    const original = window.fetch;
    window.fetch = fetchMock as unknown as typeof fetch;
    const consoleError = console.error;
    const quiet = () => {};
    console.error = quiet;
    const log = new ActionLog();
    const stop = record({
      log,
      route: () => location.pathname,
      ignoreUrl: (url) => url.includes('/feedback'),
      ignoreElement: () => false,
      request: (url) => requestPattern(url, location.origin),
    });

    const name = document.getElementById('name') as HTMLInputElement;
    name.value = 'Mette Jensen';
    name.click();
    document.getElementById('s')!.click();
    document.querySelector<HTMLButtonElement>('[data-testid=go]')!.click();
    history.pushState({}, '', '/acme/issues/WEB-7');
    await new Promise((r) => setTimeout(r, 0));
    await fetch('/api/v1/workspaces/acme/issues/WEB-7?expand=all');
    await fetch('/api/v1/feedback');
    console.error(new TypeError('x is undefined'));

    const labels = log.list().map((a) => `${a.kind} ${a.label}`);
    expect(labels).toContain('click input[text] "Name"');
    expect(labels).toContain('click button (go)');
    expect(labels).toContain('route /acme/issues/WEB-7');
    expect(labels.find((l) => l.startsWith('request'))).toMatch(/^request GET \/api\/v1\/workspaces\/acme\/issues\/:key\?expand 404 \(\d+ ms\) · abc123$/);
    expect(labels.filter((l) => l.startsWith('request'))).toHaveLength(1);
    expect(labels.find((l) => l.startsWith('error'))).toMatch(/^error console\.error: TypeError: x is undefined/);
    expect(labels.join('\n')).not.toMatch(/Mette|Anna/);

    stop();
    expect(window.fetch).toBe(fetchMock);
    expect(console.error).toBe(quiet);
    window.fetch = original;
    console.error = consoleError;
  });

  it('logs only the kind of a logged object, never its content', () => {
    expect(errorLabel([{ response: { data: { privateNote: 'confidential draft' } } }])).toBe('[object]');
    expect(errorLabel(['Save failed', new Response('secret body'), 404])).toBe('Save failed [Response] 404');
  });

  it("doesn't name a control by text inside an editor it points at", () => {
    document.body.innerHTML = `<div contenteditable="true"><p id="draft">confidential draft</p></div><button id="b" aria-labelledby="draft">Preview</button>`;
    expect(clickLabel(document.getElementById('b')!)).toBe('button "Preview"');
  });

  it('logs breakpoints, not every pixel', () => {
    expect(breakpoint(375)).toBe('xs');
    expect(breakpoint(800)).toBe('md');
    expect(breakpoint(1920)).toBe('2xl');
  });

  it('gives an error its message and top frame without the host', () => {
    const error = new Error('Drop target index -1');
    error.stack = 'Error: Drop target index -1\n    at onDrop (https://app.test/assets/Board.js:164:9)\n    at x (y.js:1:1)';
    expect(errorLabel([error])).toBe('Error: Drop target index -1 (onDrop (/assets/Board.js:164:9))');
  });
});
