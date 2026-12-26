// The action log (task 047 §1): a ring buffer of the last 100 route changes, clicks, requests, errors and breakpoint
// changes. Never typed text, input values or response bodies, and nothing inside [data-sensitive].

import { fieldLabel, fieldOf, isSensitive, labelledByText, safeText } from './dom';
import { pathPattern } from './paths';

export type ActionKind = 'route' | 'click' | 'request' | 'error' | 'resize';

export interface Action {
  /** ISO 8601, the browser's clock. */
  at: string;
  kind: ActionKind;
  label: string;
}

export const MAX_ACTIONS = 100;
const MAX_LABEL = 300;
const MAX_TEXT = 40;

export class ActionLog {
  private readonly entries: Action[] = [];

  constructor(private readonly max = MAX_ACTIONS) {}

  add(kind: ActionKind, label: string, at = new Date()): void {
    const text = label.replace(/\s+/g, ' ').trim();
    if (!text) return;
    this.entries.push({ at: at.toISOString(), kind, label: truncate(text, MAX_LABEL) });
    if (this.entries.length > this.max) this.entries.splice(0, this.entries.length - this.max);
  }

  /** Oldest first. */
  list(): Action[] {
    return [...this.entries];
  }
}

export function truncate(text: string, max: number): string {
  return text.length <= max ? text : `${text.slice(0, max - 1)}…`;
}

const CLICKABLE =
  'button, a[href], summary, label, [role=button], [role=link], [role=tab], [role=menuitem], [role=option], ' +
  '[role=checkbox], [role=switch], [role=radio], [role=treeitem], [role=gridcell], [role=row], [data-testid]';

/** How a click is named: its test id, else its aria-label, else role and visible text. Null inside [data-sensitive]. */
export function clickLabel(target: Element): string | null {
  if (isSensitive(target)) return null;
  // A field or editor, also a click on the text inside one: its kind and name, never its content.
  const field = fieldOf(target);
  if (field) {
    const testid = field.closest('[data-testid]')?.getAttribute('data-testid');
    const name = field.getAttribute('aria-label') ?? (labelledByText(field) || fieldLabel(field)) ?? field.getAttribute('name') ?? '';
    const kind = field.matches('input, textarea, select') ? roleOf(field) : (field.getAttribute('role') ?? 'editor');
    return [kind, name && `"${truncate(name, MAX_TEXT)}"`, testid && `(${testid})`].filter(Boolean).join(' ');
  }
  const el = target.closest(CLICKABLE) ?? target;
  // A plain icon in a sensitive button: the button's name is still sensitive.
  if (isSensitive(el)) return null;
  const testid = el.closest('[data-testid]')?.getAttribute('data-testid');
  const role = roleOf(el);
  if (testid) return `${role} (${testid})`;
  const aria = el.getAttribute('aria-label') || labelledByText(el);
  if (aria) return `${role} "${truncate(aria, MAX_TEXT)}"`;
  const text = safeText(el);
  return text ? `${role} "${truncate(text, MAX_TEXT)}"` : role;
}

function roleOf(el: Element): string {
  const role = el.getAttribute('role');
  if (role) return role;
  const tag = el.tagName.toLowerCase();
  if (tag === 'a') return 'link';
  if (tag === 'input') return `input[${(el as HTMLInputElement).type || 'text'}]`;
  return tag;
}

/** An error, a rejection reason or console.error's arguments: the message and the top stack frame. */
export function errorLabel(values: unknown[]): string {
  return values
    .map((value) => {
      if (value instanceof Error) {
        const frame = value.stack
          ?.split('\n')
          .map((line) => line.trim())
          .find((line) => /^at\s|@/.test(line));
        const at = frame ? ` (${frame.replace(/^at\s+/, '').replace(/^.*@/, '').replace(/https?:\/\/[^/]+/, '')})` : '';
        return `${value.name}: ${value.message}${at}`;
      }
      if (typeof value === 'string') return value;
      if (typeof value === 'number' || typeof value === 'boolean' || value === null || value === undefined) return String(value);
      // An object may hold a response body or a form's values: only its kind goes in the log.
      const kind = (value as object).constructor?.name;
      return `[${kind && kind !== 'Object' ? kind : typeof value}]`;
    })
    .join(' ');
}

/** Tailwind's breakpoints: a change between them is logged, not every pixel of a resize. */
export function breakpoint(width: number): string {
  if (width < 640) return 'xs';
  if (width < 768) return 'sm';
  if (width < 1024) return 'md';
  if (width < 1280) return 'lg';
  if (width < 1536) return 'xl';
  return '2xl';
}

const CORRELATION = ['x-correlation-id', 'x-request-id', 'request-id', 'traceresponse'];

export interface RecorderOptions {
  log: ActionLog;
  /** The page's route pattern; the path with IDs replaced when the host gives none. */
  route: () => string;
  /** The widget's own requests and elements are left out. */
  ignoreUrl: (url: string) => boolean;
  ignoreElement: (el: Element) => boolean;
  /** A request's URL as it goes in the log. */
  request: (url: string) => string;
}

/** Starts recording; returns a function that stops it and puts back what it wrapped. */
export function record(opts: RecorderOptions): () => void {
  const { log } = opts;
  const win = window;
  const undo: (() => void)[] = [];
  // Aborted on stop: removes listeners still waiting on requests in flight.
  const stopped = new AbortController();
  undo.push(() => stopped.abort());
  const on = <K extends keyof WindowEventMap>(type: K, fn: (e: WindowEventMap[K]) => void, capture = false) => {
    win.addEventListener(type, fn, capture);
    undo.push(() => win.removeEventListener(type, fn, capture));
  };

  // Routes: history calls, back and forward, hash changes. Logged only when the pattern changes.
  let lastRoute = '';
  const route = () => {
    const pattern = opts.route();
    if (pattern && pattern !== lastRoute) {
      lastRoute = pattern;
      log.add('route', pattern);
    }
  };
  route();
  for (const name of ['pushState', 'replaceState'] as const) {
    const original = win.history[name];
    win.history[name] = function (this: History, ...args: Parameters<History['pushState']>) {
      const result = original.apply(this, args);
      // After the router has settled, so a host's routePattern() reads the new route.
      setTimeout(route, 0);
      return result;
    };
    undo.push(() => (win.history[name] = original));
  }
  on('popstate', route);
  on('hashchange', route);

  // Clicks, in the capture phase so a handler that stops propagation still shows up.
  on(
    'click',
    (e) => {
      const target = e.target instanceof Element ? e.target : null;
      if (!target || opts.ignoreElement(target)) return;
      const label = clickLabel(target);
      if (label) log.add('click', label);
    },
    true,
  );

  // Requests: method, path pattern, status, duration and a correlation id. Never a body.
  const originalFetch = win.fetch;
  if (originalFetch) {
    win.fetch = async function (input: RequestInfo | URL, init?: RequestInit) {
      const url = input instanceof Request ? input.url : String(input);
      if (opts.ignoreUrl(url)) return originalFetch.call(win, input, init);
      const method = (init?.method ?? (input instanceof Request ? input.method : 'GET')).toUpperCase();
      const started = performance.now();
      try {
        const response = await originalFetch.call(win, input, init);
        log.add('request', requestText(method, opts.request(url), response.status, started, (n) => response.headers.get(n)));
        return response;
      } catch (error) {
        log.add('request', `${method} ${opts.request(url)} failed (${elapsed(started)})`);
        throw error;
      }
    };
    undo.push(() => (win.fetch = originalFetch));
  }
  const xhr = win.XMLHttpRequest?.prototype;
  if (xhr) {
    const { open, send } = xhr;
    const meta = new WeakMap<XMLHttpRequest, { method: string; url: string }>();
    xhr.open = function (this: XMLHttpRequest, method: string, url: string | URL, ...rest: unknown[]) {
      meta.set(this, { method: method.toUpperCase(), url: String(url) });
      return (open as (...a: unknown[]) => void).call(this, method, url, ...rest);
    };
    xhr.send = function (this: XMLHttpRequest, body?: Document | XMLHttpRequestBodyInit | null) {
      const m = meta.get(this);
      if (m && !opts.ignoreUrl(m.url)) {
        const started = performance.now();
        this.addEventListener(
          'loadend',
          () => log.add('request', requestText(m.method, opts.request(m.url), this.status, started, (n) => this.getResponseHeader(n))),
          { once: true, signal: stopped.signal },
        );
      }
      return send.call(this, body);
    };
    undo.push(() => {
      xhr.open = open;
      xhr.send = send;
    });
  }

  // Errors: console.error, uncaught errors and unhandled rejections.
  const consoleError = win.console.error;
  win.console.error = function (...args: unknown[]) {
    log.add('error', `console.error: ${errorLabel(args)}`);
    return consoleError.apply(this, args);
  };
  undo.push(() => (win.console.error = consoleError));
  on('error', (e) => log.add('error', errorLabel([e.error ?? e.message])));
  on('unhandledrejection', (e) => log.add('error', `Unhandled rejection: ${errorLabel([e.reason])}`));

  // Breakpoints.
  let lastBreakpoint = breakpoint(win.innerWidth);
  on('resize', () => {
    const now = breakpoint(win.innerWidth);
    if (now !== lastBreakpoint) {
      lastBreakpoint = now;
      log.add('resize', `${win.innerWidth} × ${win.innerHeight} (${now})`);
    }
  });

  return () => undo.reverse().forEach((fn) => fn());
}

function requestText(
  method: string,
  path: string,
  status: number,
  started: number,
  header: (name: string) => string | null,
): string {
  const correlation = CORRELATION.map(header).find(Boolean);
  const id = correlation ? ` · ${truncate(correlation, 64)}` : '';
  return `${method} ${path} ${status || 'failed'} (${elapsed(started)})${id}`;
}

function elapsed(started: number): string {
  return `${Math.round(performance.now() - started)} ms`;
}

/** The default route pattern: the page's path with IDs replaced. */
export function currentRoute(): string {
  return pathPattern(location.pathname + location.search + location.hash);
}
