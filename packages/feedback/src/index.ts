// @kupro/feedback (task 047 §1): a feedback button that sends a screenshot, the last actions and the browser context
// to Kupro, where the report lands as an issue.

import { ActionLog, currentRoute, record, type Action } from './actions';
import { collectContext, type FeedbackContext } from './context';
import { format, strings, type Strings } from './i18n';
import { buildOutline } from './outline';
import { h, icon, Panel } from './panel';
import { capture, type Screenshot } from './screenshot';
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

export function createFeedback(options: FeedbackOptions): Feedback {
  const t = strings(options.locale, options.strings);
  const endpoint = new URL(options.endpoint, location.href).href.replace(/\/$/, '');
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

  const isOurs = (el: Element) => el === host || host.contains(el);
  const stop = record({
    log,
    route,
    ignoreUrl: (url) => {
      try {
        return new URL(url, location.href).href.startsWith(endpoint);
      } catch {
        return false;
      }
    },
    ignoreElement: isOurs,
  });

  let fab: HTMLButtonElement | undefined;
  let panel: Panel | undefined;
  let opening = false;
  let destroyed = false;
  let returnFocus: HTMLElement | null = null;

  const ready = (async () => {
    const remote: Appearance | null = options.key ? await loadAppearance(endpoint, options.key) : null;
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
    const active = document.activeElement;
    returnFocus = fab ?? (active instanceof HTMLElement && !isOurs(active) ? active : null);
    fab?.setAttribute('aria-busy', 'true');
    if (fab) fab.disabled = true;

    // The page as it is now, before the dialog covers it.
    let actions: Action[];
    let context: FeedbackContext;
    let outline: string;
    let screenshot: Screenshot | null = null;
    try {
      actions = log.list();
      context = collectContext(route(), safe(options.context));
      outline = buildOutline(document.body, isOurs);
      try {
        screenshot = await capture((node) => node === host);
      } catch (error) {
        console.warn('Kupro feedback: the screenshot failed.', error);
      }
      const flash = h('div', { class: 'flash' });
      wrap.append(flash);
      setTimeout(() => flash.remove(), 300);
    } finally {
      fab?.removeAttribute('aria-busy');
      if (fab) fab.disabled = false;
      opening = false;
    }
    if (destroyed) return;

    panel = new Panel({
      t,
      screenshot,
      actions,
      context,
      outline,
      close,
      send: async (draft) => {
        const extra = (await options.headers?.()) ?? {};
        const body = buildRequest(draft, screenshot, actions, context, outline, safe(options.reporter));
        const result = await post(endpoint, options.key, extra, body, t);
        if (result.ok) {
          close();
          toast(format(t.thanks, { reference: result.reference }));
          options.onSent?.(result.reference);
        }
        return result;
      },
    });
    wrap.append(panel.scrim, panel.card);
    panel.focus();
  }

  function close(): void {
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
    setTimeout(() => el.remove(), 4000);
  }

  return {
    open,
    close,
    ready,
    destroy() {
      destroyed = true;
      stop();
      host.remove();
    },
  };
}

function safe<T>(fn: (() => T) | undefined): T | undefined {
  try {
    return fn?.();
  } catch {
    return undefined;
  }
}
