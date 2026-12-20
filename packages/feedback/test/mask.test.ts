import { CAPTURE_DEADLINE_MS, capture, maskClone, pageBackground, scramble, sensitiveRects } from '../src/screenshot';
import { textOn, light } from '../src/tokens';

const domToJpeg = vi.hoisted(() => vi.fn<() => Promise<string>>(() => new Promise(() => {})));
vi.mock('modern-screenshot', () => ({ domToJpeg }));

describe('the masked screenshot', () => {
  it('scrambles and blurs field values, editors and [data-sensitive], and greys sensitive images', () => {
    const root = document.createElement('div');
    root.innerHTML = `
      <h1>Class 4B</h1>
      <input type="email" value="mette@havnelab.dk">
      <input type="checkbox" checked>
      <textarea>CPR 010203-1234</textarea>
      <div contenteditable="true"><p>Draft about Anna</p></div>
      <div contenteditable="false">Static</div>
      <section data-sensitive><span>Anna Hansen</span><img src="anna.jpg" srcset="anna@2x.jpg 2x"></section>
      <img data-sensitive src="photo.jpg">`;
    (root.querySelector('input[type=email]') as HTMLInputElement).value = 'typed@example.dk';
    maskClone(root);

    const html = root.innerHTML;
    expect(html).not.toMatch(/mette|havnelab|typed|010203|1234|Anna|Hansen|Draft|anna\.jpg|photo\.jpg/);
    expect(root.querySelector('h1')!.textContent).toBe('Class 4B');
    expect(root.querySelector('[contenteditable=false]')!.textContent).toBe('Static');

    const email = root.querySelector('input[type=email]') as HTMLInputElement;
    expect(email.getAttribute('value')).toBe('xxxxx@xxxxxxxx.xx');
    expect(email.style.filter).toBe('blur(4px)');
    expect((root.querySelector('input[type=checkbox]') as HTMLElement).style.filter).toBe('');
    expect(root.querySelector('textarea')!.textContent).toBe('xxx 000000-0000');
    expect((root.querySelector('[data-sensitive] span')!.parentElement as HTMLElement).style.filter).toBe('blur(4px)');
    for (const img of Array.from(root.querySelectorAll('img'))) {
      expect(img.getAttribute('src')).toMatch(/^data:image\/svg\+xml,/);
      expect(img.hasAttribute('srcset')).toBe(false);
    }
  });

  it('keeps the shape of the text', () => {
    expect(scramble('Æble 12, Ø!')).toBe('xxxx 00, x!');
  });

  it('greys a sensitive photo drawn as a CSS background', () => {
    const root = document.createElement('div');
    root.innerHTML = `<div data-sensitive><span class="avatar" style="background-image: url(anna.jpg)"></span></div>`;
    maskClone(root);
    const avatar = root.querySelector<HTMLElement>('.avatar')!;
    expect(avatar.style.backgroundImage).toBe('none');
    expect(root.innerHTML).not.toContain('anna.jpg');
  });

  it('renders on the html background when the body has none, never on black', () => {
    document.body.style.background = 'transparent';
    document.documentElement.style.background = 'rgb(250, 250, 250)';
    expect(pageBackground()).toBe('rgb(250, 250, 250)');
    document.documentElement.style.background = '';
    expect(pageBackground()).toBe('#ffffff');
  });

  it('hides ::before and ::after text inside sensitive blocks', () => {
    const root = document.createElement('div');
    maskClone(root);
    expect(root.querySelector('style')!.textContent).toContain('[data-sensitive]::before');
  });

  it('finds sensitive canvases and videos, which the renderer swaps out, by where they are', () => {
    document.body.innerHTML = `<canvas data-sensitive></canvas><div data-sensitive><video></video></div><canvas></canvas>`;
    const [a, b] = Array.from(document.querySelectorAll('canvas, video'));
    const rect = (x: number) => () => ({ left: x, top: 10, width: 50, height: 40, right: x + 50, bottom: 50, x, y: 10, toJSON: () => ({}) }) as DOMRect;
    a!.getBoundingClientRect = rect(0);
    b!.getBoundingClientRect = rect(100);
    expect(sensitiveRects().map((r) => r.left)).toEqual([0, 100]);
    document.body.innerHTML = '';
  });

  it('gives up on a render that hangs, so the report can go without a screenshot', async () => {
    vi.useFakeTimers();
    try {
      const pending = capture(() => false);
      const outcome = expect(pending).rejects.toThrow('timed out');
      await vi.advanceTimersByTimeAsync(CAPTURE_DEADLINE_MS + 1);
      await outcome;
    } finally {
      vi.useRealTimers();
    }
  });

  it('takes no screenshot when the page changes between the two copies', async () => {
    const before = window.location.href;
    const render = () => Promise.resolve('data:image/jpeg;base64,UkFX');
    domToJpeg.mockImplementationOnce(render).mockImplementationOnce(() => {
      window.history.pushState(null, '', '/another-page');
      return render();
    });
    try {
      await expect(capture(() => false)).rejects.toThrow('page changed');
    } finally {
      window.history.replaceState(null, '', before);
    }
  });

  it('picks the more readable text colour for the button', () => {
    expect(textOn('#999999')).toBe(light.ink);
    expect(textOn('#7a2c5e')).toBe(light.panel);
  });
});
