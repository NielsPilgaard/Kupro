import type { TFunction } from 'i18next';
import { problemCode } from '../ai/ai';

/** The sites typed into one field, split on commas, spaces and new lines (the API normalises each). */
export const splitSites = (text: string) =>
  text
    .split(/[\s,]+/)
    .map((s) => s.trim())
    .filter(Boolean);

/** A key's short form for lists: the prefix and its last four characters. */
export const keyHint = (key: string) => `${key.slice(0, 8)}…${key.slice(-4)}`;

export type SnippetKind = 'npm' | 'module';

/** The embed code for a key, as in `packages/feedback/README.md`. */
export function snippet(kind: SnippetKind, { endpoint, key, locale }: { endpoint: string; key: string; locale: string }) {
  const options = `{ endpoint: '${endpoint}', key: '${key}', locale: '${locale}' }`;
  if (kind === 'npm')
    return [
      'npm install @kupro/feedback',
      '',
      "import { createFeedback } from '@kupro/feedback';",
      '',
      'createFeedback({',
      `  endpoint: '${endpoint}',`,
      `  key: '${key}',`,
      `  locale: '${locale}',`,
      '  reporter: () => ({ ref: user.id, name: user.name, email: user.email }),',
      '});',
    ].join('\n');
  return ['<script type="module">', "  import { createFeedback } from '/assets/feedback/feedback.js';", `  createFeedback(${options});`, '</script>'].join(
    '\n',
  );
}

const known = ['origin_invalid', 'project_not_found', 'feedback_key_revoked', 'feedback_key_not_found', 'feedback_agent_unavailable'] as const;
type Known = (typeof known)[number];

/** What went wrong, for an error the feedback key endpoints answer with. */
export function errorText(t: TFunction, error: unknown) {
  const code = problemCode(error);
  return known.includes(code as Known) ? t(`feedback.errors.${code as Known}`) : t('feedback.errors.failed');
}
