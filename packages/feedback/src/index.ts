// @kupro/feedback (task 047 §1): a feedback button that sends a screenshot, the last actions and the browser context
// to Kupro, where the report lands as an issue.

import { ActionLog, currentRoute, record, type Action } from './actions';
import { capture } from './capture';
import { collectContext, type FeedbackContext } from './context';
import { format, strings, type Strings } from './i18n';
import { buildOutline } from './outline';
import { h, icon, Panel } from './panel';
import { requestPattern } from './paths';
import type { Screenshot } from './screenshot';
import { buildRequest, loadAppearance, post, type Appearance, type Reporter } from './send';
import { css } from './styles';
import { textOn } from './tokens';

export type { Strings } from './i18n';
export type { Reporter } from './send';

export interface FeedbackOptions {
  /** The intake: `https://api.kupro.eu/api/v1/feedback`, or the host's own relay. */
  endpoint: string;
  /** The publishable key, `kfb_pub_…`, in direct mode. Without one the widget posts to `endpoint` as is (relay). */
  key?: string;
  /** `en` or `da`; the browser's language when left out. */
  locale?: string;
  /** Replaces any of the built-in strings. */
  strings?: Partial<Strings>;
  /** Who is reporting, as the host knows them. */
  reporter?: () => Reporter | undefined;
  /** The host's own context: `appVersion` has its own field, the rest is listed as is (up to 20 entries). */
  context?: () => Record<string, unknown>;
  /** The current route as a pattern, e.g. `/:slug/classes/:id`, so IDs never reach a report. Default: the path with
   * IDs, keys and query values replaced. */
  routePattern?: () => string;
  /** A request's path in the action log, after IDs, keys and query values are replaced: replace what only the host
   * knows to be private, e.g. a tenant's slug. */
  requestPattern?: (path: string) => string;
  /** floating: the widget's own button; none: the host calls `open()` from its own. Default: the key's setting. */
  trigger?: 'floating' | 'none';
  position?: 'bottom-right' | 'bottom-left';
  buttonText?: string;
  /** The floating button's colour, `#rrggbb`. */
  accent?: string;
  /** Default auto: follows the system. */
  theme?: 'auto' | 'light' | 'dark';
  /** Extra headers for each report, e.g. a relay's own auth. */
  headers?: () => Record<string, string> | Promise<Record<string, string>>;
  /** Called with the issue's reference once a report is filed. */
  onSent?: (reference: string) => void;
}

export interface Feedback {
  /** Takes the screenshot and opens the dialog. */
  open(): Promise<void>;
  close(): void;
  /** Removes the widget and stops recording. */
  destroy(): void;
  /** Resolves once the button's appearance is known and the button is shown (or left out). */
  ready: Promise<void>;
}

const HOST_ATTR = 'data-kupro-feedback';

/** One widget a page: it wraps fetch, XHR, history and console.error, and two would undo each other's wrappers. */
let active: Feedback | undefined;

/** Creates the widget. A page has one: creating another destroys the first. */
export function createFeedback(options: FeedbackOptions): Feedback {
  active?.destroy();
  const t = strings(options.locale, options.strings);
  // Reports go to the endpoint exactly as given (a relay's route may end in a slash); the config sits under it.
  const endpoint = new URL(options.endpoint, location.href).href;
  const base = endpoint.replace(/\/$/, '');
  const log = new ActionLog();
  const route = () => {
    try {
      return options.routePattern?.() || currentRoute();
    } catch {
      return currentRoute();
    }
  };

  const host = h('div', { [HOST_ATTR]: '' });
  const shadow = host.attachShadow({ mode: 'open' });
  const wrap = h('div', { class: 'kf', 'data-theme': options.theme ?? 'auto' });
  shadow.append(h('style', {}, css), wrap);
  document.body.append(host);
  // A host's shortcuts see a key pressed in here as pressed on a plain div: typing "c" would open its dialogs, and
  // Enter on the button would be taken from it. So the dialog's keys stay inside, and the button's own two.
  for (const type of ['keydown', 'keypress', 'keyup'] as const) {
    wrap.addEventListener(type, (e) => {
      const press = (e.key === 'Enter' || e.key === ' ') && !e.ctrlKey && !e.metaKey && !e.altKey;
      // By class: Escape has closed the panel by the time it gets here.
      if (press || (e.target as Element).closest('.card')) e.stopPropagation();
    });
  }

  const isOurs = (el: Element) => el === host || host.contains(el);
  const stop = record({
    log,
    route,
    ignoreUrl: (url) => {
      try {
        return new URL(url, location.href).href.startsWith(base);
      } catch {
        return false;
      }
    },
    ignoreElement: isOurs,
    request: (url) => {
      const path = requestPattern(url, location.origin);
      try {
        return options.requestPattern?.(path) ?? path;
      } catch {
        // Better no path than one the host would have changed.
        return '';
      }
    },
  });

  let fab: HTMLButtonElement | undefined;
  let panel: Panel | undefined;
  let opening = false;
  let destroyed = false;
  // Bumped by close(): an open still taking its screenshot then doesn't show the dialog.
  let generation = 0;
  let returnFocus: HTMLElement | null = null;

  const ready = (async () => {
    const remote: Appearance | null = options.key ? await loadAppearance(base, options.key) : null;
    if (destroyed) return;
    if (options.key && remote === null) {
      console.warn('Kupro feedback: the key is unknown or revoked; the button stays hidden.');
      return;
    }
    const trigger = options.trigger ?? remote?.trigger ?? 'floating';
    if (trigger !== 'floating') return;
    const left = (options.position ?? remote?.position) === 'bottom-left' || (!options.position && remote?.position === 'bottomLeft');
    const accent = options.accent ?? remote?.accent ?? undefined;
    fab = h('button', { type: 'button', class: `fab ${left ? 'left' : 'right'}`, 'data-testid': 'feedback-open' }, icon('bubble'), options.buttonText ?? remote?.buttonText ?? t.trigger);
    if (accent && /^#[0-9a-f]{6}$/i.test(accent)) {
      fab.style.setProperty('--fab-bg', accent);
      fab.style.setProperty('--fab-ink', textOn(accent));
    }
    fab.addEventListener('click', () => void open());
    wrap.append(fab);
  })();

  async function open(): Promise<void> {
    if (destroyed) return;
    if (panel) return panel.focus();
    if (opening) return;
    opening = true;
    const mine = ++generation;
    const active = document.activeElement;
    returnFocus = fab ?? (active instanceof HTMLElement && !isOurs(active) ? active : null);
    fab?.setAttribute('aria-busy', 'true');
    if (fab) fab.disabled = true;

    // The page as it is now, before the dialog covers it.
    let actions: Action[];
    let context: FeedbackContext;
    let outline: string;
    let reporter: Reporter | undefined;
    let screenshot: Promise<Screenshot | null> = Promise.resolve(null);
    try {
      actions = log.list();
      // Who reports is read with the page state, so a later sign-in can't put another person's name on it.
      reporter = safe(options.reporter);
      context = collectContext(route(), safe(options.context));
      outline = buildOutline(document.body, isOurs);
      // The dialog opens once the page is copied, not once the copy is drawn: opening it moves the focus, which
      // could close the very menu the report is about.
      await new Promise<void>((copied) => {
        screenshot = capture((node) => node === host, copied).catch((error: unknown) => {
          console.warn('Kupro feedback: the screenshot failed.', error);
          return null;
        });
        void screenshot.then(() => copied());
      });
      const flash = h('div', { class: 'flash' });
      wrap.append(flash);
      setTimeout(() => flash.remove(), 300);
    } finally {
      fab?.removeAttribute('aria-busy');
      if (fab) fab.disabled = false;
      opening = false;
    }
    if (destroyed || mine !== generation) return;

    // Sending the same report again, after a failure or a lost answer, files it once; a changed one is a new report.
    let last: { draft: string; id?: string } | undefined;
    const current: Panel = new Panel({
      t,
      screenshot,
      actions,
      context,
      outline,
      reporter,
      close,
      send: async (draft) => {
        const extra = (await options.headers?.()) ?? {};
        const written = JSON.stringify(draft);
        // randomUUID is missing on a plain http site: its reports go without an id.
        if (last?.draft !== written) last = { draft: written, id: crypto.randomUUID?.() };
        const body = buildRequest(draft, await screenshot, actions, context, outline, reporter, last.id);
        const result = await post(endpoint, options.key, extra, body, t);
        if (result.ok) {
          // Only this report's dialog: the host may have closed it and opened another meanwhile.
          if (panel === current) close();
          const news = result.updates === 'on' ? ` ${t.newsOn}` : result.updates === 'confirm' ? ` ${t.newsConfirm}` : '';
          toast(format(t.thanks, { reference: result.reference }) + news);
          options.onSent?.(result.reference);
        }
        return result;
      },
    });
    panel = current;
    wrap.append(panel.scrim, panel.card);
    panel.focus();
  }

  function close(): void {
    generation++;
    if (!panel) return;
    panel.scrim.remove();
    panel.card.remove();
    panel = undefined;
    returnFocus?.focus();
    returnFocus = null;
  }

  function toast(message: string): void {
    const el = h('div', { class: 'toast', role: 'status', 'data-testid': 'feedback-toast' }, icon('check'), h('span', {}, message));
    wrap.append(el);
    // Long enough to read: about 15 characters a second, and never less than 4 seconds.
    setTimeout(() => el.remove(), Math.max(4000, message.length * 65));
  }

  const feedback: Feedback = {
    open,
    close,
    ready,
    destroy() {
      if (destroyed) return;
      destroyed = true;
      stop();
      host.remove();
      if (active === feedback) active = undefined;
    },
  };
  active = feedback;
  return feedback;
}

function safe<T>(fn: (() => T) | undefined): T | undefined {
  try {
    return fn?.();
  } catch {
    return undefined;
  }
}
