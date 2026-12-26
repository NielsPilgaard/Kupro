import { CAPTURE_DEADLINE_MS, capture } from '../src/capture';
import { maskClone, offScreen, pageBackground, scramble, sensitiveRects } from '../src/screenshot';
import { textOn, light } from '../src/tokens';

type Options = { filter: (node: Node) => boolean; onCloneEachNode: (clone: Node) => void; onCloneNode: () => void };
const lib = vi.hoisted(() => ({
  createContext: vi.fn(async (_: Element, options: object) => ({ ...options, drawImageCount: 0 })),
  destroyContext: vi.fn(),
  domToForeignObjectSvg: vi.fn<(context: object) => Promise<SVGElement>>(() => new Promise(() => {})),
}));
vi.mock('modern-screenshot', () => lib);

const at = (left: number, top: number, width = 50, height = 40) => () =>
  ({ left, top, width, height, right: left + width, bottom: top + height, x: left, y: top, toJSON: () => ({}) }) as DOMRect;

describe('the masked screenshot', () => {
  it('scrambles field values, editors and [data-sensitive], and greys sensitive images', () => {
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
    expect(html).not.toContain('blur');
    expect(root.querySelector('textarea')!.textContent).toBe('xxx 000000-0000');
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
    expect(root.querySelector('style')!.textContent).toContain('[data-kf-masked]::before');
  });

  it('shows what is marked data-sensitive="false" inside a sensitive page, but never what someone typed', () => {
    const root = document.createElement('div');
    root.innerHTML = `
      <div data-sensitive>
        <nav data-sensitive="false"><a>Elever</a><img src="logo.png"><b data-sensitive>Anna</b><input value="Bo" placeholder="Search"></nav>
        <input placeholder="Message Anna">
        <div contenteditable="true"><p data-sensitive="false">Typed</p><img src="pasted.png"></div>
      </div>`;
    maskClone(root);
    expect(root.querySelector('nav a')!.textContent).toBe('Elever');
    expect(root.querySelector('nav img')!.getAttribute('src')).toBe('logo.png');
    expect(root.querySelector('nav input')!.getAttribute('placeholder')).toBe('Search');
    expect(root.querySelector('nav')!.hasAttribute('data-kf-masked')).toBe(false);
    expect(root.innerHTML).not.toMatch(/Anna|Bo"|Typed|pasted/);
  });

  it('tints filler text, but adds nothing around spaces, in fields or in SVG text', () => {
    const root = document.createElement('div');
    root.innerHTML = `<h1>Pupils</h1><div data-sensitive><b>Anna</b> <i>Bo</i><select><option>4B</option></select><svg width="20"><text>AH</text></svg></div>`;
    maskClone(root);
    const tinted = Array.from(root.querySelectorAll('[data-kf-filler]'));
    expect(tinted.map((el) => `${el.parentElement!.tagName} ${el.textContent}`)).toEqual(['B xxxx', 'I xx']);
    expect(root.querySelector('style')!.textContent).toContain('[data-kf-filler]{background:');
    expect(root.textContent).not.toMatch(/Anna|Bo|4B|AH/);
  });

  it('keeps small icons in sensitive blocks and greys larger drawings', () => {
    const root = document.createElement('div');
    root.innerHTML = `<div data-sensitive><svg width="20"><path d="M0 0"/></svg><svg style="width: 300px"><path d="M1 1"/></svg><svg width="24"><image href="anna.jpg"/></svg><svg><path d="M2 2"/></svg></div>`;
    maskClone(root);
    expect(Array.from(root.querySelectorAll('svg')).map((svg) => svg.childNodes.length)).toEqual([1, 0, 0, 0]);
  });

  it('finds sensitive canvases and videos, which the renderer swaps out, by where they are', () => {
    document.body.innerHTML = `<canvas data-sensitive></canvas><div data-sensitive><video></video></div><canvas></canvas>`;
    const [a, b] = Array.from(document.querySelectorAll('canvas, video'));
    a!.getBoundingClientRect = at(0, 10);
    b!.getBoundingClientRect = at(100, 10);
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

  it('takes no screenshot of another page than the one the reporter was on', async () => {
    const before = window.location.href;
    const copied = vi.fn();
    lib.domToForeignObjectSvg.mockImplementationOnce(async (context) => {
      window.history.pushState(null, '', '/another-page');
      (context as Options).onCloneNode();
      return document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    });
    try {
      await expect(capture(() => false, copied)).rejects.toThrow('page changed');
      expect(copied).not.toHaveBeenCalled();
      expect(lib.destroyContext).toHaveBeenCalled();
    } finally {
      window.history.replaceState(null, '', before);
    }
  });

  it("leaves out what is off the screen: its content isn't copied and its images aren't fetched", async () => {
    document.body.innerHTML = `<div id="seen"><img src="http://x.test/seen.png"></div><div id="far"><p>Far down</p></div>
      <div id="menu"><p>Open menu</p></div><span id="inline"><b>x</b></span><img id="lazy" src="http://x.test/lazy.png">`;
    const el = (id: string) => document.getElementById(id)!;
    el('seen').getBoundingClientRect = at(0, 0);
    el('seen').firstElementChild!.getBoundingClientRect = at(0, 0);
    for (const id of ['far', 'menu', 'inline', 'lazy']) el(id).getBoundingClientRect = at(0, 5000);
    // A menu shown from something scrolled away.
    el('menu').firstElementChild!.getBoundingClientRect = at(0, 100);
    const off = offScreen();
    expect(['seen', 'far', 'menu', 'inline'].map((id) => off(el(id)))).toEqual([false, true, false, false]);

    let options!: Options;
    lib.domToForeignObjectSvg.mockImplementationOnce(async (context) => {
      options = context as Options;
      throw new Error('enough');
    });
    await expect(capture(() => false)).rejects.toThrow('enough');
    expect(options.filter(el('far'))).toBe(true);
    expect(options.filter(el('far').firstChild!)).toBe(false);
    const copy = (img: Element) => {
      options.filter(img);
      const clone = img.cloneNode() as HTMLImageElement;
      options.onCloneEachNode(clone);
      return clone.src;
    };
    expect(copy(el('lazy'))).toMatch(/^data:image\/gif/);
    expect(copy(el('seen').firstElementChild!)).toBe('http://x.test/seen.png');
    document.body.innerHTML = '';
  });

  it('picks the more readable text colour for the button', () => {
    expect(textOn('#999999')).toBe(light.ink);
    expect(textOn('#7a2c5e')).toBe(light.panel);
  });
});
