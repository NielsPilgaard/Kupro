import type { FeedbackOptions } from './index';

/** What embed.js reads from its own tag: the widget module beside it, and the options for Kupro's intake. */
export function embedOptions(tag: Element | null, pageLang: string): { module: string; options: FeedbackOptions } | null {
  const key = tag instanceof HTMLScriptElement ? tag.dataset.key?.trim() : undefined;
  if (!key || !(tag instanceof HTMLScriptElement) || !tag.src) return null;
  const here = new URL(tag.src);
  return {
    module: new URL('feedback.js', here).href,
    options: { endpoint: new URL('/api/v1/feedback', here).href, key, locale: pageLang || undefined },
  };
}
