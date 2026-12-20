// The screenshot (task 047 §1, D5): the page as the reporter sees it, rendered from the DOM, so no screen-share
// prompt. Two renders: raw, for workspace Owners only, and masked, with the text in fields, editors and
// [data-sensitive] scrambled and blurred and sensitive images greyed. The library loads on the first click.

import { light } from './tokens';

export interface Screenshot {
  contentType: 'image/jpeg';
  /** Base64, no data: prefix. */
  masked: string;
  raw: string;
  width: number;
  height: number;
}

const MEDIA = 'img, svg, canvas, video, picture';
const MAX_BASE64 = Math.floor((5 * 1024 * 1024 * 4) / 3) - 1024;
const GREY = `data:image/svg+xml,${encodeURIComponent(
  `<svg xmlns="http://www.w3.org/2000/svg" width="1" height="1"><rect width="1" height="1" fill="${light.mute}"/></svg>`,
)}`;

/** Masks a cloned page in place. Field values and sensitive text become same-length filler, then are blurred, so the
 * masked copy holds none of the original characters. */
export function maskClone(root: Element): void {
  // Text drawn by ::before and ::after inside a sensitive block is dropped.
  const style = root.ownerDocument.createElement('style');
  style.textContent =
    '[data-sensitive]::before,[data-sensitive]::after,[data-sensitive] *::before,[data-sensitive] *::after{content:none!important}';
  root.appendChild(style);
  const blur = (el: Element) => (el as HTMLElement).style?.setProperty('filter', 'blur(4px)', 'important');
  const fields = root.querySelectorAll<HTMLElement>('input, textarea, select');
  for (const field of Array.from(fields)) {
    const type = field.getAttribute('type');
    if (type === 'checkbox' || type === 'radio' || type === 'range' || type === 'color') continue;
    if (field.hasAttribute('value')) field.setAttribute('value', scramble(field.getAttribute('value') ?? ''));
    if ('value' in field && typeof field.value === 'string' && field.tagName !== 'SELECT') {
      (field as HTMLInputElement).value = scramble((field as HTMLInputElement).value);
    }
    if (field.tagName === 'TEXTAREA' || field.tagName === 'SELECT') scrambleText(field);
    blur(field);
  }
  const blocks = root.querySelectorAll('[contenteditable]:not([contenteditable=false]), [data-sensitive]');
  for (const block of Array.from(blocks)) {
    if (block.matches(MEDIA)) {
      greyOut(block);
      continue;
    }
    scrambleText(block);
    blur(block);
    if (block.hasAttribute('data-sensitive')) {
      block.querySelectorAll(MEDIA).forEach(greyOut);
      // Photos drawn as CSS backgrounds (avatars) are greyed too; the clone carries its styles inline.
      for (const el of [block, ...Array.from(block.querySelectorAll('*'))]) {
        const style = (el as HTMLElement).style;
        if (style?.backgroundImage && style.backgroundImage !== 'none') {
          style.setProperty('background-image', 'none', 'important');
          style.setProperty('background-color', light.mute, 'important');
        }
      }
    }
  }
}

function greyOut(el: Element): void {
  const html = el as HTMLElement;
  if (el.tagName === 'IMG') {
    el.removeAttribute('srcset');
    el.setAttribute('src', GREY);
  } else {
    html.replaceChildren?.();
    if (el.tagName === 'VIDEO') el.removeAttribute('poster');
  }
  html.style?.setProperty('background', light.mute, 'important');
  html.style?.setProperty('filter', 'none', 'important');
}

function scrambleText(el: Element): void {
  const walker = el.ownerDocument.createTreeWalker(el, NodeFilter.SHOW_TEXT);
  for (let node = walker.nextNode(); node; node = walker.nextNode()) node.nodeValue = scramble(node.nodeValue ?? '');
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

// The renderer swaps a canvas, a video or an iframe for a new element without the page's attributes, so a sensitive
// one is greyed afterwards, by its place on the screen.
const SWAPPED =
  'canvas[data-sensitive], video[data-sensitive], iframe[data-sensitive], [data-sensitive] canvas, [data-sensitive] video, [data-sensitive] iframe';

/** Where sensitive canvases, videos and iframes are on screen. */
export function sensitiveRects(): DOMRect[] {
  return Array.from(document.querySelectorAll(SWAPPED))
    .map((el) => el.getBoundingClientRect())
    .filter((r) => r.width > 0 && r.height > 0 && r.bottom > 0 && r.right > 0 && r.top < window.innerHeight && r.left < window.innerWidth);
}

async function greyOver(dataUrl: string, rects: DOMRect[], quality: number): Promise<string> {
  const img = new Image();
  img.src = dataUrl;
  await img.decode();
  const canvas = document.createElement('canvas');
  canvas.width = img.naturalWidth;
  canvas.height = img.naturalHeight;
  const ctx = canvas.getContext('2d');
  if (!ctx) throw new Error('no canvas');
  ctx.drawImage(img, 0, 0);
  ctx.fillStyle = light.mute;
  const k = img.naturalWidth / window.innerWidth;
  for (const r of rects) ctx.fillRect(r.left * k, r.top * k, r.width * k, r.height * k);
  return canvas.toDataURL('image/jpeg', quality);
}

/** Gives up on a render that hangs (a stalled video, say): the report then goes without a screenshot. */
export const CAPTURE_DEADLINE_MS = 15_000;

/** Renders the visible part of the page twice. `exclude` leaves the widget out. */
export function capture(exclude: (node: Node) => boolean): Promise<Screenshot> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const deadline = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new Error('screenshot timed out')), CAPTURE_DEADLINE_MS);
  });
  return Promise.race([render(exclude), deadline]).finally(() => clearTimeout(timer));
}

async function render(exclude: (node: Node) => boolean): Promise<Screenshot> {
  const { domToJpeg } = await import('modern-screenshot');
  const doc = document.documentElement;
  const width = window.innerWidth;
  const height = window.innerHeight;
  const scrolled = window.scrollX || window.scrollY;
  const swapped = sensitiveRects();
  const page = window.location.href;
  const once = async (masked: boolean, scale: number, quality: number) => {
    let url = await domToJpeg(doc, {
      width,
      height,
      scale,
      quality,
      timeout: 8000,
      backgroundColor: pageBackground(),
      // The window's own scroll: shift the page so the visible part is what renders.
      style: scrolled ? { transform: `translate(${-window.scrollX}px, ${-window.scrollY}px)` } : undefined,
      filter: (node) => !exclude(node),
      features: { restoreScrollPosition: true },
      onCloneNode: masked ? (clone) => maskClone(clone as Element) : undefined,
    });
    if (masked && swapped.length) url = await greyOver(url, swapped, quality);
    return url.slice(url.indexOf(',') + 1);
  };
  // Sharp on a high-density screen, but within the API's 5 MB a copy.
  const scale = Math.min(window.devicePixelRatio || 1, 2);
  let masked = await once(true, scale, 0.9);
  let raw = await once(false, scale, 0.9);
  if (masked.length > MAX_BASE64 || raw.length > MAX_BASE64) {
    masked = await once(true, 1, 0.75);
    raw = await once(false, 1, 0.75);
  }
  if (masked.length > MAX_BASE64 || raw.length > MAX_BASE64) throw new Error('screenshot too large');
  // Two renders of two pages: the reporter would approve one and send the other.
  if (window.location.href !== page) throw new Error('the page changed during the screenshot');
  return { contentType: 'image/jpeg', masked, raw, width, height };
}
