import { useTranslation } from 'react-i18next';

/** Hours in the user's locale: "8h" / "4,5 t" (design guide: writing in the UI). */
export function useHours() {
  const { t, i18n } = useTranslation();
  const number = new Intl.NumberFormat(i18n.language, { maximumFractionDigits: 1 });
  return (hours: number) => t('units.hours', { value: number.format(hours) });
}

export function useDate() {
  const { i18n } = useTranslation();
  const options = { day: 'numeric', month: 'short' } as const;
  const format = new Intl.DateTimeFormat(i18n.language, options);
  // A date without a time is a calendar day that parses as UTC midnight: in local time it shows the day before west of UTC.
  const calendarDay = new Intl.DateTimeFormat(i18n.language, { ...options, timeZone: 'UTC' });
  return (iso: string | null | undefined) => (iso ? (iso.length === 10 ? calendarDay : format).format(new Date(iso)) : '');
}

/** "17 Oct, 09:16": for lists where several items share a day. */
export function useDateTime() {
  const { i18n } = useTranslation();
  const format = new Intl.DateTimeFormat(i18n.language, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
  return (iso: string) => format.format(new Date(iso));
}

/** "3 min ago" / "for 3 min. siden"; older than a week shows the date. */
export function useRelativeTime() {
  const { i18n } = useTranslation();
  const relative = new Intl.RelativeTimeFormat(i18n.language, { numeric: 'auto', style: 'short' });
  const date = new Intl.DateTimeFormat(i18n.language, { day: 'numeric', month: 'short' });
  return (iso: string) => {
    const seconds = (new Date(iso).getTime() - Date.now()) / 1000;
    const abs = Math.abs(seconds);
    if (abs < 60) return relative.format(Math.round(seconds), 'second');
    if (abs < 3600) return relative.format(Math.round(seconds / 60), 'minute');
    if (abs < 86_400) return relative.format(Math.round(seconds / 3600), 'hour');
    if (abs < 7 * 86_400) return relative.format(Math.round(seconds / 86_400), 'day');
    return date.format(new Date(iso));
  };
}

const danish: Record<string, string> = { æ: 'ae', ø: 'oe', å: 'aa', Æ: 'AE', Ø: 'OE', Å: 'AA' };

/** Plain Latin letters: æ ø å as ae oe aa, other accents dropped (é → e). */
function ascii(text: string) {
  return text
    .replace(/[æøåÆØÅ]/g, (c) => danish[c] ?? c)
    .normalize('NFKD')
    .replace(/\p{M}/gu, '');
}

/** Workspace URL id from its name: "Æblegården ApS" → "aeblegaarden-aps". */
export function slugOf(name: string) {
  return ascii(name.toLowerCase()).replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 40);
}

/** Project key from its name: "Ærø Webshop" → "AERO". */
export function keyOf(name: string) {
  return ascii(name.toUpperCase()).replace(/[^A-Z0-9]/g, '').replace(/^[0-9]+/, '').slice(0, 4);
}

/** What a typed key may hold: letters and digits, a letter first, at most 10. */
export function cleanKey(text: string) {
  return ascii(text.toUpperCase()).replace(/[^A-Z0-9]/g, '').replace(/^[0-9]+/, '').slice(0, 10);
}

/** A key from the name that isn't taken: "Kupro Feedback" next to KUPR → "KUPF", else KUPR2, KUPR3, … */
export function freeKeyOf(name: string, taken: Iterable<string>) {
  const used = new Set(taken);
  const base = keyOf(name);
  if (base.length < 2 || !used.has(base)) return base;
  const words = ascii(name.toUpperCase()).split(/[^A-Z0-9]+/).map((w) => w.replace(/^[0-9]+/, '')).filter(Boolean);
  const [first, ...others] = words;
  if (first && others.length > 0) {
    const rest = others.slice(0, 3).map((w) => w[0]).join('');
    const mixed = first.slice(0, Math.max(1, 4 - rest.length)) + rest;
    if (mixed.length > 1 && !used.has(mixed)) return mixed;
  }
  let key = base;
  for (let n = 2; used.has(key); n++) key = `${base}${n}`;
  return key;
}
