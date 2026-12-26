// Talking to the intake (task 047 §2): the button's appearance and the report. The body matches the API's
// FeedbackRequest; screenshots travel in it as base64.

import type { Action } from './actions';
import type { FeedbackContext } from './context';
import type { Strings } from './i18n';
import type { Draft, Kind, Priority, SendResult } from './panel';
import type { Screenshot } from './screenshot';

export interface Reporter {
  ref?: string;
  name?: string;
  email?: string;
}

export interface Appearance {
  trigger: 'floating' | 'none';
  position: 'bottomRight' | 'bottomLeft';
  buttonText: string | null;
  accent: string | null;
}

export interface FeedbackRequest {
  description: string;
  screenshot?: { contentType: string; masked: string; raw: string };
  mark?: { x: number; y: number };
  kind?: Kind;
  priority?: Priority;
  actions: Action[];
  context: FeedbackContext;
  outline: string;
  reporter?: Reporter;
  submissionId?: string;
}

const KEY_HEADER = 'X-Kupro-Feedback-Key';
/** Two screenshots of up to 5 MB each can take a while on a slow line. */
export const SEND_DEADLINE_MS = 120_000;

export function buildRequest(
  draft: Draft,
  screenshot: Screenshot | null,
  actions: Action[],
  context: FeedbackContext,
  outline: string,
  reporter: Reporter | undefined,
  submissionId?: string,
): FeedbackRequest {
  const shot = draft.attach && screenshot ? screenshot : null;
  const field = (value: unknown, max: number) =>
    value === undefined || value === null || value === '' ? undefined : String(value).slice(0, max);
  const email = field(reporter?.email, 320);
  const who = reporter && {
    ref: field(reporter.ref, 100),
    name: field(reporter.name, 100),
    // The API refuses a report whose email isn't one: leave it out instead.
    email: email && /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email) ? email : undefined,
  };
  return {
    description: draft.description.slice(0, 5000),
    screenshot: shot ? { contentType: shot.contentType, masked: shot.masked, raw: shot.raw } : undefined,
    mark: shot ? draft.mark : undefined,
    kind: draft.kind,
    priority: draft.priority,
    actions,
    context,
    outline,
    reporter: who && (who.ref || who.name || who.email) ? who : undefined,
    submissionId,
  };
}

export async function post(
  endpoint: string,
  key: string | undefined,
  headers: Record<string, string>,
  body: FeedbackRequest,
  t: Strings,
): Promise<SendResult> {
  // A deadline over the upload and the answer, so a stalled connection can't hold the dialog.
  const signal = AbortSignal.timeout(SEND_DEADLINE_MS);
  try {
    const response = await fetch(endpoint, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', ...headers, ...(key ? { [KEY_HEADER]: key } : {}) },
      body: JSON.stringify(body),
      signal,
    });
    if (response.ok) {
      const received = (await response.json().catch(() => ({}))) as Partial<Extract<SendResult, { ok: true }>>;
      return { ok: true, reference: received.reference ?? '', updates: received.updates };
    }
    if (response.status === 429) return { ok: false, message: t.limited };
    if (response.status === 401 || response.status === 403) return { ok: false, message: t.refused };
    if (response.status === 400 || response.status === 413) return { ok: false, message: t.invalid };
    return { ok: false, message: t.failed };
  } catch {
    return { ok: false, message: t.failed };
  }
}

/** The key's appearance from Settings, or null when the key is unknown or revoked. Defaults when the API can't be reached. */
export async function loadAppearance(endpoint: string, key: string): Promise<Appearance | null> {
  const fallback: Appearance = { trigger: 'floating', position: 'bottomRight', buttonText: null, accent: null };
  try {
    const response = await fetch(`${endpoint.replace(/\/$/, '')}/config?key=${encodeURIComponent(key)}`);
    if (response.status === 401 || response.status === 404) return null;
    if (!response.ok) return fallback;
    return { ...fallback, ...((await response.json()) as Partial<Appearance>) };
  } catch {
    return fallback;
  }
}
