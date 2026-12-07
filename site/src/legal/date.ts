// The day the legal pages take effect, as YYYY-MM-DD (manual step E2). Set it once, the day Kupro goes public.
// A later change to one page gets its own date there.
export const legalDate = '';

/** The date as each language writes it, or a visible placeholder until it is set. */
export function legalDateText(locale: 'en' | 'da'): string {
  if (!legalDate) return locale === 'da' ? '[dato for lancering]' : '[go-live date]';
  return new Date(`${legalDate}T12:00:00Z`).toLocaleDateString(locale === 'da' ? 'da-DK' : 'en-GB', {
    day: 'numeric',
    month: 'long',
    year: 'numeric',
    timeZone: 'UTC',
  });
}
