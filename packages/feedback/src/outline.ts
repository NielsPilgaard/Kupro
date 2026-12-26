// The page outline (task 047 §1): landmarks, headings, buttons, links, fields, tables and lists, test ids, widths and
// an overflow flag, as compact JSON. It lets an agent that can't see the screenshot reason about a layout bug. Text
// comes from UI chrome only (names of controls, headings, column headers): never a field's value, never anything
// inside [data-sensitive], and lists and tables give their size and first item, not every row.

import { fieldLabel, isSensitive, labelledByText, safeText } from './dom';

export interface OutlineNode {
  /** Role or tag: nav, main, h2, button, link, input[email], table, list… */
  r: string;
  /** Accessible name, truncated. */
  n?: string;
  /** data-testid. */
  id?: string;
  /** Width in CSS pixels, for landmarks, dialogs, tables and lists. */
  w?: number;
  /** 1 when its content is wider than it is and spills out. */
  o?: 1;
  /** Rows or items, for tables and lists. */
  rows?: number;
  /** Column headers, for tables. */
  cols?: string[];
  /** 1 when it is [data-sensitive]: only what is marked `data-sensitive="false"` inside it is outlined. */
  s?: 1;
  c?: OutlineNode[];
}

export interface Outline {
  viewport: { w: number; h: number };
  /** 1 when the page itself scrolls sideways. */
  o?: 1;
  tree: OutlineNode[];
}

export const MAX_OUTLINE = 20_000;
const MAX_NAME = 60;

const LANDMARK_TAGS: Record<string, string> = {
  header: 'header',
  nav: 'nav',
  main: 'main',
  aside: 'aside',
  footer: 'footer',
  form: 'form',
  dialog: 'dialog',
  search: 'search',
};
const LANDMARK_ROLES = new Set([
  'banner',
  'navigation',
  'main',
  'complementary',
  'contentinfo',
  'form',
  'dialog',
  'alertdialog',
  'region',
  'search',
  'toolbar',
  'tablist',
  'menu',
  'tabpanel',
]);
const CONTROL_ROLES = new Set(['button', 'link', 'tab', 'menuitem', 'checkbox', 'switch', 'radio', 'combobox', 'textbox', 'searchbox']);

export function buildOutline(root: Element, ignore: (el: Element) => boolean): string {
  const win = root.ownerDocument.defaultView ?? window;
  const docEl = root.ownerDocument.documentElement;
  // Shrink the budget until the JSON fits the API's limit.
  for (let budget = 600; ; budget = Math.floor(budget / 2)) {
    const state = { left: budget };
    const tree = isSensitive(root) ? shown(root, ignore, state) : children(root, ignore, state);
    const outline: Outline = {
      viewport: { w: Math.round(win.innerWidth), h: Math.round(win.innerHeight) },
      ...(docEl.scrollWidth > docEl.clientWidth + 1 ? { o: 1 as const } : {}),
      tree,
    };
    const json = JSON.stringify(outline);
    if (json.length <= MAX_OUTLINE || budget < 10) return json.slice(0, MAX_OUTLINE);
  }
}

function children(el: Element, ignore: (el: Element) => boolean, state: { left: number }): OutlineNode[] {
  const out: OutlineNode[] = [];
  for (const child of Array.from(el.children)) {
    if (state.left <= 0) break;
    out.push(...visit(child, ignore, state));
  }
  return out;
}

function visit(el: Element, ignore: (el: Element) => boolean, state: { left: number }): OutlineNode[] {
  if (ignore(el) || hidden(el)) return [];
  const tag = el.tagName.toLowerCase();
  if (tag === 'script' || tag === 'style' || tag === 'template' || tag === 'noscript' || tag === 'svg') return [];

  const role = el.getAttribute('role');
  const testid = el.getAttribute('data-testid') ?? undefined;
  if (el.hasAttribute('data-sensitive') && isSensitive(el)) {
    state.left--;
    const c = shown(el, ignore, state);
    return [{ r: role ?? tag, ...(testid ? { id: testid } : {}), s: 1, ...(c.length ? { c } : {}) }];
  }

  const kind = classify(el, tag, role);
  if (!kind && !testid) return children(el, ignore, state);
  state.left--;
  const node: OutlineNode = { r: kind ?? tag };
  if (testid) node.id = testid;

  if (kind === 'table') {
    // Column headers only: a row header holds the row's own content. Without a thead, the first row counts when it
    // is all headers.
    const first = el.querySelector('tr');
    const headerRow = first && Array.from(first.children).every((cell) => cell.tagName === 'TH') ? first : null;
    const headers = Array.from(el.querySelectorAll('thead th, [role=columnheader]'))
      .concat(el.querySelector('thead') || !headerRow ? [] : Array.from(headerRow.children))
      .filter((th) => th.getAttribute('scope') !== 'row')
      .slice(0, 20)
      .map((th) => clip(safeText(th)));
    node.cols = headers.filter(Boolean);
    node.rows =
      el.querySelectorAll('tbody tr').length ||
      Array.from(el.querySelectorAll('[role=row]')).filter((row) => !row.querySelector('[role=columnheader]')).length;
    size(el, node, true);
    return [node];
  }
  if (kind === 'list') {
    const items = Array.from(el.children).filter((c) => !hidden(c));
    node.rows = items.length;
    size(el, node, true);
    // The first item's outline shows what a row holds.
    // Checked like any other element before looking inside it.
    const first = items[0];
    if (first && !ignore(first)) {
      const c = first.hasAttribute('data-sensitive') ? visit(first, ignore, state) : children(first, ignore, state);
      if (c.length) node.c = c;
    }
    return [node];
  }

  const name = accessibleName(el, kind);
  if (name) node.n = name;
  const landmark = kind !== undefined && (LANDMARK_TAGS[tag] === kind || LANDMARK_ROLES.has(kind));
  size(el, node, landmark);
  if (kind === undefined || landmark) {
    const c = children(el, ignore, state);
    if (c.length) node.c = c;
  }
  return [node];
}

/** The parts of a sensitive element that are marked `data-sensitive="false"`. */
function shown(el: Element, ignore: (el: Element) => boolean, state: { left: number }): OutlineNode[] {
  if (!el.querySelector('[data-sensitive=false]')) return [];
  const out: OutlineNode[] = [];
  for (const child of Array.from(el.children)) {
    if (state.left <= 0) break;
    if (ignore(child) || hidden(child)) continue;
    out.push(...(child.getAttribute('data-sensitive') === 'false' ? visit(child, ignore, state) : shown(child, ignore, state)));
  }
  return out;
}

function classify(el: Element, tag: string, role: string | null): string | undefined {
  if (role && (LANDMARK_ROLES.has(role) || CONTROL_ROLES.has(role))) return role;
  if (role === 'grid' || role === 'table' || role === 'treegrid') return 'table';
  if (role === 'list' || role === 'listbox' || role === 'tree') return 'list';
  if (role === 'heading') return `h${el.getAttribute('aria-level') ?? 2}`;
  if (LANDMARK_TAGS[tag]) return LANDMARK_TAGS[tag];
  if (tag === 'section' && (el.hasAttribute('aria-label') || el.hasAttribute('aria-labelledby'))) return 'region';
  if (/^h[1-6]$/.test(tag)) return tag;
  if (tag === 'button' || tag === 'summary') return 'button';
  if (tag === 'a' && el.hasAttribute('href')) return 'link';
  if (tag === 'input') {
    const type = (el as HTMLInputElement).type || 'text';
    return type === 'hidden' ? undefined : `input[${type}]`;
  }
  if (tag === 'textarea' || tag === 'select') return tag;
  if (el.getAttribute('contenteditable') === 'true' || el.getAttribute('contenteditable') === '') return 'editor';
  if (tag === 'table') return 'table';
  if (tag === 'ul' || tag === 'ol') return 'list';
  return undefined;
}

/** The control's name, never its value: aria-label, its label, else its text for buttons, headings and nav links. */
function accessibleName(el: Element, kind: string | undefined): string | undefined {
  const aria = el.getAttribute('aria-label');
  if (aria) return clip(aria);
  const labelledby = labelledByText(el);
  if (labelledby) return clip(labelledby);
  if (!kind) return undefined;
  if (kind.startsWith('input') || kind === 'textarea' || kind === 'select' || kind === 'editor' || kind === 'textbox') {
    const label = fieldLabel(el);
    if (label) return clip(label);
    return clip(el.getAttribute('placeholder')) || undefined;
  }
  // A link's text is content unless it is navigation.
  if (kind === 'link' && !el.closest('nav, [role=navigation]')) return undefined;
  if (kind === 'button' || kind === 'link' || kind === 'tab' || kind === 'menuitem' || /^h[1-6]$/.test(kind)) {
    return clip(safeText(el)) || undefined;
  }
  return undefined;
}

function size(el: Element, node: OutlineNode, withWidth: boolean): void {
  const html = el as HTMLElement;
  if (withWidth) {
    const w = Math.round(el.getBoundingClientRect().width);
    if (w) node.w = w;
  }
  if (html.scrollWidth > html.clientWidth + 1 && html.clientWidth > 0) {
    const overflowX = getComputedStyle(el).overflowX;
    if (overflowX === 'visible') node.o = 1;
  }
}

function hidden(el: Element): boolean {
  if (el.hasAttribute('hidden') || el.getAttribute('aria-hidden') === 'true') return true;
  const check = (el as HTMLElement).checkVisibility;
  if (typeof check !== 'function' || check.call(el)) return false;
  // `display: contents` has no box of its own, so checkVisibility says no, but its children show.
  return getComputedStyle(el).display !== 'contents';
}

function clip(text: string | null | undefined): string {
  const t = (text ?? '').replace(/\s+/g, ' ').trim();
  return t.length <= MAX_NAME ? t : `${t.slice(0, MAX_NAME - 1)}…`;
}
