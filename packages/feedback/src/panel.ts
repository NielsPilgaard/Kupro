// The dialog (task 047 §1, owner's pick: 01's button opening 03's dialog). The masked screenshot comes first, large;
// one click marks the spot that goes wrong, and with the keyboard Enter places the mark in the centre and the arrow
// keys move it. Then one text field, a line on what is sent, and Send.

import type { Action } from './actions';
import type { FeedbackContext } from './context';
import { format, type Strings } from './i18n';
import type { Screenshot } from './screenshot';
import type { Reporter } from './send';

export interface Mark {
  x: number;
  y: number;
}

export const KINDS = ['bug', 'idea'] as const;
export type Kind = (typeof KINDS)[number];
export const PRIORITIES = ['low', 'medium', 'high', 'urgent'] as const;
export type Priority = (typeof PRIORITIES)[number];

export interface Draft {
  description: string;
  kind?: Kind;
  priority?: Priority;
  attach: boolean;
  mark?: Mark;
}

/** `updates`: whether the reporter gets emails about it, now or once they confirm their address. */
export type SendResult = { ok: true; reference: string; updates?: 'none' | 'confirm' | 'on' } | { ok: false; message: string };

export interface PanelOptions {
  t: Strings;
  /** Still being drawn when the dialog opens. Null when it couldn't be taken; it never rejects. */
  screenshot: Promise<Screenshot | null>;
  actions: Action[];
  context: FeedbackContext;
  outline: string;
  /** Who the report is sent as, shown before sending. */
  reporter?: Reporter;
  send: (draft: Draft) => Promise<SendResult>;
  close: () => void;
}

const ICONS = {
  x: '<path d="M4 4l8 8M12 4l-8 8"/>',
  bubble: '<path d="M2.5 3.5h11v7.5H7l-3 2.5V11H2.5z"/><path d="M5.5 6.5h5M5.5 8.5h3"/>',
  check: '<path d="M3 8.5 6.5 12 13 4.5"/>',
};

export function icon(name: keyof typeof ICONS): SVGElement {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('viewBox', '0 0 16 16');
  svg.setAttribute('class', 'ico');
  svg.setAttribute('aria-hidden', 'true');
  svg.innerHTML = ICONS[name];
  return svg;
}

/** Creates an element; children may be strings (as text, never HTML) or nodes. */
export function h<K extends keyof HTMLElementTagNameMap>(
  tag: K,
  attrs: Record<string, string | boolean | undefined> = {},
  ...children: (Node | string | null | undefined | false)[]
): HTMLElementTagNameMap[K] {
  const el = document.createElement(tag);
  for (const [name, value] of Object.entries(attrs)) {
    if (value === undefined || value === false) continue;
    el.setAttribute(name, value === true ? '' : value);
  }
  for (const child of children) if (child) el.append(child);
  return el;
}

const STEP = 0.02;
const BIG_STEP = 0.1;

export class Panel {
  readonly scrim: HTMLDivElement;
  readonly card: HTMLDivElement;
  private readonly text: HTMLTextAreaElement;
  private readonly error: HTMLParagraphElement;
  private readonly sendButton: HTMLButtonElement;
  private readonly live: HTMLSpanElement;
  private shot?: HTMLButtonElement;
  private frame?: HTMLSpanElement;
  private markEl?: HTMLSpanElement;
  private removeMark?: HTMLButtonElement;
  private mark: Mark | undefined;
  private attach = true;
  private kind: Kind | undefined;
  private priority: Priority | undefined;
  private busy = false;
  /** False until the screenshot is there to see: nobody sends one they couldn't look at or leave out. */
  private ready = false;

  constructor(private readonly o: PanelOptions) {
    const { t } = o;
    this.scrim = h('div', { class: 'scrim', 'data-testid': 'feedback-scrim' });
    this.scrim.addEventListener('click', () => this.cancel());

    const titleId = 'kf-title';
    this.card = h('div', {
      class: 'card',
      role: 'dialog',
      'aria-modal': 'true',
      'aria-labelledby': titleId,
      'data-testid': 'feedback-dialog',
    });
    const closeButton = h('button', { type: 'button', class: 'btn ghost icon', 'aria-label': t.close, 'data-testid': 'feedback-close' }, icon('x'));
    closeButton.addEventListener('click', () => this.cancel());

    this.live = h('span', { class: 'vh', 'aria-live': 'polite' });
    this.text = h('textarea', { 'aria-label': t.ask, placeholder: t.ask, maxlength: '5000', 'data-testid': 'feedback-text', rows: '3' });
    this.error = h('p', { class: 'err', role: 'alert', hidden: true, 'data-testid': 'feedback-error' });
    this.text.addEventListener('input', () => {
      if (this.text.value.trim()) this.error.hidden = true;
    });

    const body = h(
      'div',
      { class: 'body' },
      this.screenshotSlot(),
      h('div', { class: 'ask' }, this.text, this.error),
      h(
        'div',
        { class: 'choices' },
        this.choice('kind', t.kind, KINDS, (kind) => (this.kind = kind)),
        this.choice('priority', t.priority, PRIORITIES, (priority) => (this.priority = priority)),
      ),
      this.what(),
      this.live,
    );

    const cancel = h('button', { type: 'button', class: 'btn ghost', 'data-testid': 'feedback-cancel' }, t.cancel);
    cancel.addEventListener('click', () => this.cancel());
    this.sendButton = h('button', { type: 'button', class: 'btn pri', disabled: true, 'data-testid': 'feedback-send' }, t.send, ' ', h('kbd', {}, 'Ctrl ↵'));
    this.sendButton.addEventListener('click', () => void this.send());

    this.card.append(
      h('header', {}, h('h2', { id: titleId }, t.title), closeButton),
      body,
      h('footer', {}, h('span', { class: 'brand' }, 'Kupro'), cancel, this.sendButton),
    );
    this.card.addEventListener('keydown', (e) => this.onKey(e));
  }

  focus(): void {
    this.text.focus();
  }

  /** A row of buttons, none pressed at first; pressing the chosen one again clears it. */
  private choice<T extends Kind | Priority>(id: string, label: string, values: readonly T[], choose: (value: T | undefined) => void): Node {
    const buttons = values.map((value) =>
      h('button', { type: 'button', class: 'chip', 'aria-pressed': 'false', 'data-testid': `feedback-${id}-${value}` }, this.o.t[value]),
    );
    buttons.forEach((button, i) =>
      button.addEventListener('click', () => {
        const on = button.getAttribute('aria-pressed') !== 'true';
        buttons.forEach((b) => b.setAttribute('aria-pressed', String(on && b === button)));
        choose(on ? values[i] : undefined);
      }),
    );
    return h('div', { class: 'choice', role: 'group', 'aria-labelledby': `kf-${id}` }, h('span', { class: 'note', id: `kf-${id}` }, label), h('div', { class: 'chips' }, ...buttons));
  }

  /** Holds the picture's place until it is drawn, so the dialog opens at once and nothing jumps. */
  private screenshotSlot(): Node {
    const wait = h('div', { class: 'shot wait', role: 'status', 'data-testid': 'feedback-capturing' }, this.o.t.capturing);
    wait.style.aspectRatio = `${window.innerWidth} / ${window.innerHeight}`;
    const slot = h('div', {}, wait);
    void this.o.screenshot.then((screenshot) => {
      slot.replaceChildren(this.screenshotSection(screenshot));
      this.ready = true;
      this.sendButton.disabled = false;
    });
    return slot;
  }

  private screenshotSection(screenshot: Screenshot | null): Node {
    const { t } = this.o;
    if (!screenshot) return h('p', { class: 'note', 'data-testid': 'feedback-no-capture' }, t.noCapture);

    const img = h('img', { src: `data:${screenshot.contentType};base64,${screenshot.masked}`, alt: '', draggable: 'false' });
    this.frame = h('span', { class: 'frame' }, img);
    this.shot = h('button', { type: 'button', class: 'shot', 'aria-label': t.markLabel, 'data-testid': 'feedback-screenshot' }, this.frame);
    this.shot.addEventListener('click', (e) => this.onShotClick(e));
    this.shot.addEventListener('keydown', (e) => this.onShotKey(e));

    const toggle = h('button', { type: 'button', role: 'switch', 'aria-checked': 'true', class: 'switch', id: 'kf-attach', 'data-testid': 'feedback-attach' });
    const note = h('span', { 'data-testid': 'feedback-shot-note' }, `${t.masked} ${t.markHint}`);
    this.removeMark = h('button', { type: 'button', class: 'link', hidden: true, 'data-testid': 'feedback-unmark' }, t.removeMark);
    this.removeMark.addEventListener('click', () => this.setMark(undefined));
    toggle.addEventListener('click', () => {
      this.attach = !this.attach;
      toggle.setAttribute('aria-checked', String(this.attach));
      this.shot?.classList.toggle('off', !this.attach);
      this.shot?.setAttribute('aria-disabled', String(!this.attach));
      note.textContent = this.attach ? `${t.masked} ${t.markHint}` : t.noShot;
      if (this.markEl) this.markEl.hidden = !this.attach;
      if (this.removeMark) this.removeMark.hidden = !this.attach || !this.mark;
    });
    const label = h('label', { for: 'kf-attach' }, t.attach);
    // The switch is a button; a label's click doesn't reach it, so it forwards the click.
    label.addEventListener('click', (e) => {
      e.preventDefault();
      toggle.click();
    });
    return h(
      'div',
      { class: 'shotwrap' },
      this.shot,
      h('div', { class: 'shotbar' }, h('span', { class: 'toggle' }, toggle, label), note, this.removeMark),
    );
  }

  private onShotClick(e: MouseEvent): void {
    // A keyboard press arrives as a click with no pointer: onShotKey handles it.
    if (!this.attach || !this.frame || e.detail === 0) return;
    const r = this.frame.getBoundingClientRect();
    if (!r.width || !r.height) return;
    const x = (e.clientX - r.left) / r.width;
    const y = (e.clientY - r.top) / r.height;
    if (x < 0 || x > 1 || y < 0 || y > 1) return;
    this.setMark({ x, y });
  }

  private onShotKey(e: KeyboardEvent): void {
    // Ctrl+Enter sends the report as it is; the dialog handles it.
    if (!this.attach || ((e.ctrlKey || e.metaKey) && e.key === 'Enter')) return;
    const step = e.shiftKey ? BIG_STEP : STEP;
    const moves: Record<string, [number, number]> = { ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, -step], ArrowDown: [0, step] };
    if (e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      this.setMark({ x: 0.5, y: 0.5 });
    } else if (moves[e.key]) {
      e.preventDefault();
      const [dx, dy] = moves[e.key]!;
      const from = this.mark ?? { x: 0.5, y: 0.5 };
      this.setMark(this.mark ? { x: from.x + dx, y: from.y + dy } : from);
    } else if ((e.key === 'Delete' || e.key === 'Backspace') && this.mark) {
      e.preventDefault();
      this.setMark(undefined);
    }
  }

  private setMark(mark: Mark | undefined): void {
    const clamp = (v: number) => Math.round(Math.min(1, Math.max(0, v)) * 1000) / 1000;
    this.mark = mark && { x: clamp(mark.x), y: clamp(mark.y) };
    if (!this.mark) {
      this.markEl?.remove();
      this.markEl = undefined;
      this.live.textContent = this.o.t.unmarked;
    } else {
      this.markEl ??= this.frame?.appendChild(h('span', { class: 'mark', 'data-testid': 'feedback-mark' }));
      if (this.markEl) {
        this.markEl.style.left = `${this.mark.x * 100}%`;
        this.markEl.style.top = `${this.mark.y * 100}%`;
      }
      this.live.textContent = format(this.o.t.marked, { x: Math.round(this.mark.x * 100), y: Math.round(this.mark.y * 100) });
    }
    if (this.removeMark) this.removeMark.hidden = !this.mark;
  }

  /** What is sent, readable before sending. */
  private what(): Node {
    const { t, actions, context, outline, reporter, screenshot } = this.o;
    const copies = [h('b', {}, t.screenshot), h('pre', {}, t.screenshotCopies)];
    void screenshot.then((shot) => shot || copies.forEach((el) => el.remove()));
    const time = (iso: string) => iso.slice(11, 19);
    const log = actions.map((a) => `${time(a.at)}  ${a.kind.padEnd(7)}  ${a.label}`).join('\n');
    const ctx = [
      [context.os, context.browser].filter(Boolean).join(' · '),
      context.viewportWidth && `${context.viewportWidth} × ${context.viewportHeight} @ ${context.pixelRatio}×`,
      [context.colorScheme, context.locale, context.timeZone].filter(Boolean).join(' · '),
      context.route,
      context.appVersion,
      ...Object.entries(context.extra ?? {}).map(([k, v]) => `${k}: ${v}`),
    ]
      .filter(Boolean)
      .join('\n');
    return h(
      'div',
      { class: 'ask' },
      h('p', { class: 'note' }, t.sent),
      h(
        'details',
        { 'data-testid': 'feedback-what' },
        h('summary', {}, t.see),
        h(
          'div',
          { class: 'in' },
          ...copies,
          reporter && h('b', {}, t.sentAs),
          reporter && h('pre', { 'data-testid': 'feedback-what-reporter' }, [reporter.name, reporter.email, reporter.ref].filter(Boolean).join('\n')),
          h('b', {}, `${t.actions} (${actions.length})`),
          h('pre', { 'data-testid': 'feedback-what-actions' }, log || '–'),
          h('b', {}, t.context),
          h('pre', {}, ctx),
          h('b', {}, t.outline),
          h('pre', {}, outline),
        ),
      ),
    );
  }

  private onKey(e: KeyboardEvent): void {
    if (e.key === 'Escape') {
      e.preventDefault();
      this.cancel();
    } else if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
      e.preventDefault();
      void this.send();
    } else if (e.key === 'Tab') {
      // Focus stays in the dialog.
      const focusable = Array.from(
        this.card.querySelectorAll<HTMLElement>('button:not([disabled]):not([hidden]), textarea, summary, [tabindex]:not([tabindex="-1"])'),
      ).filter((el) => el.getClientRects().length > 0 || !el.closest('[hidden]'));
      const first = focusable[0];
      const last = focusable[focusable.length - 1];
      const active = (this.card.getRootNode() as ShadowRoot).activeElement;
      if (e.shiftKey && active === first) {
        e.preventDefault();
        last?.focus();
      } else if (!e.shiftKey && active === last) {
        e.preventDefault();
        first?.focus();
      }
    }
  }

  private cancel(): void {
    if (!this.busy) this.o.close();
  }

  async send(): Promise<void> {
    if (this.busy || !this.ready) return;
    const description = this.text.value.trim();
    if (!description) {
      this.showError(this.o.t.empty);
      this.text.focus();
      return;
    }
    this.busy = true;
    this.sendButton.disabled = true;
    this.sendButton.textContent = this.o.t.sending;
    this.error.hidden = true;
    const { kind, priority } = this;
    const attach = this.attach && (await this.o.screenshot) !== null;
    let result: SendResult;
    try {
      result = await this.o.send({ description, attach, mark: attach ? this.mark : undefined, kind, priority });
    } catch {
      // The host's headers() or reporter() threw: the dialog must stay usable.
      result = { ok: false, message: this.o.t.failed };
    }
    this.busy = false;
    if (!result.ok) {
      this.sendButton.disabled = false;
      this.sendButton.replaceChildren(this.o.t.send, ' ', h('kbd', {}, 'Ctrl ↵'));
      this.showError(result.message);
    }
  }

  private showError(message: string): void {
    this.error.textContent = message;
    this.error.hidden = false;
  }
}
