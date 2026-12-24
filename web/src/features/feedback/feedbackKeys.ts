import type { TFunction } from 'i18next';
import { problemCode } from '../ai/ai';

/** What a site can be built with; each has its own steps for the one line (prototype 07, owner's pick). */
export const platforms = ['html', 'wordpress', 'shopify', 'webflow', 'npm'] as const;
export type Platform = (typeof platforms)[number];

/** Whether this is a publishable key as the API makes them. One from a URL goes into code people copy, so it's checked. */
export const isFeedbackKey = (key: string) => /^kfb_pub_[A-Za-z0-9]{24}$/.test(key);

/** The one-line install: the web image serves the widget at /feedback/ (task 047), so this Kupro is the intake too. */
export const embedLine = (kupro: string, key: string) => `<script src="${kupro}/feedback/embed.js" data-key="${key}" async></script>`;

/** The same for an app with a bundler. */
export const npmSnippet = (kupro: string, key: string) =>
  [
    'npm install @kupro/feedback',
    '',
    "import { createFeedback } from '@kupro/feedback';",
    '',
    `createFeedback({ endpoint: '${kupro}/api/v1/feedback', key: '${key}' });`,
  ].join('\n');

/** A site's address and nothing else: on the guide page it comes from the URL, and an agent acts on what it is given. */
const siteAddress = /^(https?:\/\/)?[\p{L}\p{N}.-]{1,253}(:\d{1,5})?$/u;

/** The install as a prompt for a coding agent (Claude Code, Codex, Cursor…). English in every language, like the code. */
export const agentPrompt = (kupro: string, key: string, site: string) =>
  `Add the Kupro feedback button to ${siteAddress.test(site) ? site : 'this site'}. Visitors use it to report a bug with a screenshot.

1. Find the layout or HTML template that every page shares, and add this line once, just before </body>:

${embedLine(kupro, key)}

   In a single-page app that is usually index.html. In a framework that renders the document itself, put the same script tag in the root layout.
   The key is publishable, so it can be in the source. Don't move it to a secret.

2. Only if the app has signed-in users and I want reports to say who sent them, use the npm package instead of the line, never both:

${npmSnippet(kupro, key)}

   Pass reporter: () => ({ name, email }) with the signed-in user. Ask me before you choose this.

3. If the site sets a Content-Security-Policy, it must allow ${kupro} in script-src and connect-src, inline styles in style-src, and data: in img-src. Ask me before you loosen it.

4. Add the attribute data-sensitive to elements that show personal data. The button blurs them in screenshots and leaves them out of its log.

Leave the button's text, colour and position alone: they are set in Kupro.
When you are done, build the site and tell me which files you changed. The button may show on localhost, but Kupro refuses reports from addresses that aren't allowed for this key, so the real test is on the live site after a deploy.
`;

/** The page with the steps, for whoever edits the site. Public: the key is publishable and the page changes nothing. */
export const guideLink = (kupro: string, key: string, site: string) => `${kupro}/install/${encodeURIComponent(key)}?site=${encodeURIComponent(site)}`;

/** A site's address as people write it: the first allowed origin without `https://`. */
export const siteOf = (origins: readonly string[], fallback: string) => origins[0]?.replace(/^https:\/\//, '') ?? fallback;

const known = [
  'origin_invalid',
  'project_not_found',
  'feedback_key_revoked',
  'feedback_key_not_found',
  'feedback_agent_unavailable',
  'address_invalid',
  'feedback_notify_exists',
  'feedback_notify_full',
  'feedback_notify_confirmed',
  'feedback_notify_limit',
  'feedback_notify_unavailable',
  'feedback_notify_target_not_found',
] as const;
type Known = (typeof known)[number];

/** What went wrong, for an error the feedback key endpoints answer with. */
export function errorText(t: TFunction, error: unknown) {
  const code = problemCode(error);
  return known.includes(code as Known) ? t(`feedback.errors.${code as Known}`) : t('feedback.errors.failed');
}

/** The luminance of the widget's dark text, `light.ink` in packages/feedback/src/tokens.ts; its light text is white. */
const inkLuminance = 0.0129;

/** Whether dark text reads better than light on a button colour (`#rrggbb`), as the widget decides it. */
export function darkTextOn(hex: string) {
  const n = parseInt(hex.slice(1), 16);
  const channel = (v: number) => (v / 255 <= 0.03928 ? v / 255 / 12.92 : ((v / 255 + 0.055) / 1.055) ** 2.4);
  const lum = 0.2126 * channel((n >> 16) & 255) + 0.7152 * channel((n >> 8) & 255) + 0.0722 * channel(n & 255);
  const onInk = (Math.max(lum, inkLuminance) + 0.05) / (Math.min(lum, inkLuminance) + 0.05);
  return onInk > 1.05 / (lum + 0.05);
}
