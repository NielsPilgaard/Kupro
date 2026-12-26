// The screenshot (task 047 §1, D5): the page as the reporter sees it, rendered from the DOM, so no screen-share
// prompt. The page is copied once and drawn twice: raw, for workspace Owners only, and masked, with the text in fields,
// editors and [data-sensitive] replaced and sensitive images greyed. This file and its library are a chunk of their own, loaded on the first click (capture.ts).

import { createContext, destroyContext, domToForeignObjectSvg } from 'modern-screenshot';
import { EDITORS, isSensitive } from './dom';
import { light } from './tokens';

export interface Screenshot {
  contentType: 'image/jpeg';
  /** Base64, no data: prefix. */
  masked: string;
  raw: string;
  width: number;
  height: number;
}

const MAX_BASE64 = Math.floor((5 * 1024 * 1024 * 4) / 3) - 1024;
const GREY = `data:image/svg+xml,${encodeURIComponent(
  `<svg xmlns="http://www.w3.org/2000/svg" width="1" height="1"><rect width="1" height="1" fill="${light.mute}"/></svg>`,
)}`;
const BLANK = 'data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7';
/** An inline SVG up to this many pixels wide is an icon, not a picture of anyone. */
const ICON = 32;
const MASKED = 'data-kf-masked';
const FILLER = 'data-kf-filler';
/** Behind filler text, so it reads as hidden on purpose. Mixed from the text's colour, so it shows on any background. */
const TINT = 'color-mix(in srgb, currentColor 16%, transparent)';
/** Lighter over a whole field, which would look disabled otherwise. */
const FIELD_TINT = 'color-mix(in srgb, currentColor 7%, transparent)';

/** Masks a cloned page in place. Field values and sensitive text become same-length filler, so the masked copy holds
 * none of the original characters and the layout stays sharp; a faint tint behind it says it is hidden. `data-sensitive="false"` shows a part of a sensitive
 * block again, but never what someone typed. */
export function maskClone(root: Element): void {
  // Text drawn by ::before and ::after inside a sensitive block is dropped.
  const style = root.ownerDocument.createElement('style');
  style.textContent = `[${MASKED}]::before,[${MASKED}]::after{content:none!important}[${FILLER}]{background:${TINT};border-radius:3px}`;
  root.appendChild(style);
  mask(root, false, false);
}

function mask(el: Element, sensitive: boolean, typed: boolean): void {
  const tag = el.tagName.toLowerCase();
  if (tag === 'style') return;
  const mark = typed ? null : el.getAttribute('data-sensitive');
  if (mark !== null) sensitive = mark !== 'false';
  if (sensitive) {
    el.setAttribute(MASKED, '');
    if (isPicture(el, tag)) return greyOut(el);
    // Photos drawn as CSS backgrounds (avatars) are greyed too; the clone carries its styles inline.
    const css = (el as HTMLElement).style;
    if (css?.backgroundImage && css.backgroundImage !== 'none') {
      css.setProperty('background-image', 'none', 'important');
      css.setProperty('background-color', light.mute, 'important');
    }
  }
  if (tag === 'input' || tag === 'textarea' || tag === 'select') {
    maskField(el as HTMLInputElement, sensitive);
    typed = true;
  } else if (el.matches(EDITORS)) {
    typed = true;
  }
  for (const child of Array.from(el.childNodes)) {
    if (child.nodeType === Node.ELEMENT_NODE) mask(child as Element, sensitive, typed);
    else if ((sensitive || typed) && child.nodeType === Node.TEXT_NODE) fill(child as Text, el, tag);
  }
}

function fill(text: Text, parent: Element, tag: string): void {
  text.data = scramble(text.data);
  // Spaces between elements would become boxes of their own, and fields and SVG text can't hold a span.
  if (!text.data.trim() || ['textarea', 'select', 'option', 'optgroup'].includes(tag) || !(parent instanceof HTMLElement)) return;
  const span = parent.ownerDocument.createElement('span');
  span.setAttribute(FILLER, '');
  text.replaceWith(span);
  span.append(text);
}

function maskField(field: HTMLInputElement, sensitive: boolean): void {
  // A placeholder is the app's own text, unless it stands in something sensitive.
  const placeholder = field.getAttribute('placeholder');
  if (sensitive && placeholder) field.setAttribute('placeholder', scramble(placeholder));
  if (['checkbox', 'radio', 'range', 'color'].includes(field.getAttribute('type') ?? '')) return;
  if (field.hasAttribute('value')) field.setAttribute('value', scramble(field.getAttribute('value') ?? ''));
  if (typeof field.value === 'string' && field.tagName.toLowerCase() !== 'select') field.value = scramble(field.value);
  // Over the field's own background, and only where there is something hidden.
  if (field.getAttribute('value') || field.value || (sensitive && placeholder)) {
    field.style.setProperty('background-image', `linear-gradient(${FIELD_TINT}, ${FIELD_TINT})`, 'important');
  }
}

function isPicture(el: Element, tag: string): boolean {
  if (tag !== 'svg') return ['img', 'canvas', 'video', 'picture', 'image'].includes(tag);
  const width = parseFloat((el as SVGElement).style?.width || el.getAttribute('width') || '');
  return !(width <= ICON) || el.querySelector('image, foreignObject') !== null;
}

function greyOut(el: Element): void {
  const html = el as HTMLElement;
  const tag = el.tagName.toLowerCase();
  if (tag === 'img') {
    el.removeAttribute('srcset');
    el.setAttribute('src', GREY);
  } else if (tag === 'image') {
    el.remove();
  } else {
    html.replaceChildren?.();
    if (tag === 'video') el.removeAttribute('poster');
  }
  html.style?.setProperty('background', light.mute, 'important');
  html.style?.setProperty('filter', 'none', 'important');
}

/** Every letter and digit becomes x or 0, so the shape of the text stays but none of it is readable. */
export function scramble(text: string): string {
  return text.replace(/\p{L}/gu, 'x').replace(/\p{N}/gu, '0');
}

/** The page's background: the body's, else the html element's, else white. A transparent one would render black. */
export function pageBackground(): string {
  const opaque = (color: string) => color && color !== 'transparent' && !/^rgba\(.*,\s*0\)$/.test(color);
  return [document.body, document.documentElement].map((el) => getComputedStyle(el).backgroundColor).find(opaque) ?? light.panel;
}

const onScreen = (r: DOMRect) => r.width > 0 && r.height > 0 && r.bottom > 0 && r.right > 0 && r.top < window.innerHeight && r.left < window.innerWidth;

/** Where sensitive canvases, videos and iframes are on screen. The renderer swaps these for new elements without the
 * page's attributes, so they are greyed afterwards, by their place. */
export function sensitiveRects(): DOMRect[] {
  return Array.from(document.querySelectorAll('canvas, video, iframe'))
    .filter(isSensitive)
    .map((el) => el.getBoundingClientRect())
    .filter(onScreen);
}

/** Whether an element's content can be left out: it is off the screen, and so is everything in it. The element itself
 * is still copied, at its size, so what is on the screen stays where it is. */
export function offScreen(): (el: Element) => boolean {
  const known = new WeakMap<Element, boolean>();
  const check = (el: Element): boolean => {
    // An SVG's defs and symbols have no place of their own, but its visible parts use them.
    if (!(el instanceof HTMLElement)) return false;
    const r = el.getBoundingClientRect();
    if (!r.width || !r.height || onScreen(r)) return false;
    // The text around an inline element flows after its content.
    const { display } = getComputedStyle(el);
    if (display === 'inline' || display === 'contents') return false;
    // A dialog or a menu can sit in something scrolled away.
    return !Array.from(el.querySelectorAll('*')).some((d) => d.shadowRoot !== null || onScreen(d.getBoundingClientRect()));
  };
  return (el) => {
    let off = known.get(el);
    if (off === undefined) known.set(el, (off = check(el)));
    return off;
  };
}

/** Renders the visible part of `page`, the address the reporter was on; see `capture`. */
export async function render(page: string, exclude: (node: Node) => boolean, onCopied?: () => void): Promise<Screenshot> {
  const width = window.innerWidth;
  const height = window.innerHeight;
  const background = pageBackground();
  const scrolled = window.scrollX || window.scrollY;
  const off = offScreen();
  let sensitive: DOMRect[] = [];
  let original: Node | undefined;

  const context = await createContext(document.documentElement, {
    width,
    height,
    // The library waits this long for every image on the page, also a lazy one further down that never loads. What
    // isn't loaded yet isn't on the reporter's screen either.
    timeout: 1,
    backgroundColor: background,
    // The window's own scroll: shift the page so the visible part is what renders.
    style: scrolled ? { transform: `translate(${-window.scrollX}px, ${-window.scrollY}px)` } : undefined,
    filter: (node) => {
      original = node;
      return !exclude(node) && !(node.parentElement && off(node.parentElement));
    },
    // An image off the screen isn't fetched. An image has no children, so the last node asked about is its original.
    onCloneEachNode: (clone) => {
      if (!(original instanceof HTMLImageElement && clone instanceof HTMLImageElement) || onScreen(original.getBoundingClientRect())) return;
      clone.removeAttribute('srcset');
      clone.src = BLANK;
    },
    features: { restoreScrollPosition: true },
    onCloneNode: () => {
      // The reporter would describe one page and send another.
      if (window.location.href !== page) throw new Error('the page changed during the screenshot');
      sensitive = sensitiveRects();
      onCopied?.();
    },
  });
  context.timeout = 8000;

  // Always cleaned up: the library puts a hidden iframe on the page.
  const raw = await domToForeignObjectSvg(context).finally(() => destroyContext(context));
  const masked = raw.cloneNode(true) as SVGElement;
  maskClone(masked);
  // Safari and Firefox draw an SVG before the images in it are decoded: the library counts those, and they are redrawn.
  const redraws = Math.min(context.drawImageCount, MAX_REDRAWS);
  const images64 = await Promise.all([load(raw), load(masked)]);
  const once = (scale: number, quality: number) =>
    Promise.all(images64.map((img, i) => draw(img, { width, height, scale, quality, background, redraws, grey: i ? sensitive : [] })));

  // Sharp on a high-density screen, but within the API's 5 MB a copy.
  let shots = await once(Math.min(window.devicePixelRatio || 1, 2), 0.9);
  if (shots.some((s) => s.length > MAX_BASE64)) shots = await once(1, 0.75);
  if (shots.some((s) => s.length > MAX_BASE64)) throw new Error('screenshot too large');
  return { contentType: 'image/jpeg', raw: shots[0]!, masked: shots[1]!, width, height };
}

const MAX_REDRAWS = 10;
const REDRAW_MS = 100;

/** An SVG as a picture. A data: URL, since a blob: one with HTML in it makes the canvas unreadable. */
async function load(svg: SVGElement): Promise<HTMLImageElement> {
  // Characters XML doesn't allow would make the whole picture unreadable.
  // eslint-disable-next-line no-control-regex
  const xml = new XMLSerializer().serializeToString(svg).replace(/[\u0000-\u0008\v\f\u000E-\u001F\uD800-\uDFFF\uFFFE\uFFFF]/gu, '');
  const img = new Image();
  await new Promise<void>((resolve, reject) => {
    img.onload = () => resolve();
    img.onerror = () => reject(new Error('the page could not be drawn'));
    img.src = `data:image/svg+xml;charset=utf-8,${encodeURIComponent(xml)}`;
  });
  return img;
}

interface Drawing {
  width: number;
  height: number;
  scale: number;
  quality: number;
  background: string;
  redraws: number;
  grey: DOMRect[];
}

async function draw(img: HTMLImageElement, { width, height, scale, quality, background, redraws, grey }: Drawing): Promise<string> {
  const canvas = document.createElement('canvas');
  canvas.width = Math.floor(width * scale);
  canvas.height = Math.floor(height * scale);
  const ctx = canvas.getContext('2d');
  if (!ctx) throw new Error('no canvas');
  for (let i = 0; i <= redraws; i++) {
    if (i) await new Promise((resolve) => setTimeout(resolve, REDRAW_MS));
    ctx.fillStyle = background;
    ctx.fillRect(0, 0, canvas.width, canvas.height);
    ctx.drawImage(img, 0, 0, canvas.width, canvas.height);
  }
  ctx.fillStyle = light.mute;
  for (const r of grey) ctx.fillRect(r.left * scale, r.top * scale, r.width * scale, r.height * scale);
  const url = canvas.toDataURL('image/jpeg', quality);
  return url.slice(url.indexOf(',') + 1);
}
