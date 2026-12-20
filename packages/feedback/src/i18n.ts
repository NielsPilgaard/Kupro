// EN and DA built in; a host overrides any string through `strings` (ADR-011). Wording: docs/branding.md.

export const en = {
  trigger: 'Feedback',
  title: 'Report a problem or an idea',
  ask: 'What did you do, and what did you expect to happen?',
  attach: 'Attach screenshot',
  masked: 'Text in fields and personal details is blurred.',
  noShot: 'No screenshot will be sent.',
  markHint: 'Click the screenshot where it goes wrong (optional).',
  markLabel: 'Screenshot of the page. Click where it goes wrong, or press Enter and move the mark with the arrow keys.',
  marked: 'Marked at {x}% across, {y}% down.',
  unmarked: 'Mark removed.',
  removeMark: 'Remove mark',
  sent: 'Sent with it: the screenshot (blurred, and unblurred for the site’s administrators only), your last clicks and page changes (never what you typed), your browser and screen size.',
  see: 'See exactly what is sent',
  screenshot: 'Screenshot',
  screenshotCopies: 'The blurred copy above, which the team sees, and one without blurring that only the site’s administrators can open.',
  sentAs: 'Sent as',
  actions: 'Last actions',
  context: 'Browser and screen',
  outline: 'Page outline',
  send: 'Send',
  cancel: 'Cancel',
  sending: 'Sending…',
  thanks: 'Thanks, we got it. Reference {reference}.',
  newsConfirm: 'Once your email address is confirmed, we’ll write when something happens with it.',
  newsOn: 'We’ll email you when something happens with it.',
  empty: 'Write a few words first.',
  close: 'Close',
  capturing: 'Taking a screenshot…',
  noCapture: 'The screenshot couldn’t be taken. You can still send the report.',
  failed: 'It wasn’t sent. Check your connection and try again.',
  limited: 'Too many reports from here just now. Try again in an hour.',
  refused: 'This site can’t send feedback right now.',
  invalid: 'It wasn’t accepted. Try again without the screenshot, or with a shorter text.',
};

export type Strings = typeof en;

export const da: Strings = {
  trigger: 'Feedback',
  title: 'Fortæl os om en fejl eller en idé',
  ask: 'Hvad gjorde du, og hvad forventede du der skulle ske?',
  attach: 'Vedhæft skærmbillede',
  masked: 'Tekst i felter og personoplysninger er sløret.',
  noShot: 'Der sendes intet skærmbillede.',
  markHint: 'Klik på skærmbilledet, hvor det går galt (valgfrit).',
  markLabel: 'Skærmbillede af siden. Klik, hvor det går galt, eller tryk Enter og flyt mærket med piletasterne.',
  marked: 'Markeret {x} % inde, {y} % nede.',
  unmarked: 'Mærket er fjernet.',
  removeMark: 'Fjern mærket',
  sent: 'Sendes med: skærmbilledet (sløret, og uden sløring kun til sidens administratorer), dine seneste klik og sideskift (aldrig det du har skrevet), din browser og skærmstørrelse.',
  see: 'Se præcis hvad der sendes',
  screenshot: 'Skærmbillede',
  screenshotCopies: 'Den slørede kopi ovenfor, som teamet ser, og en uden sløring, som kun sidens administratorer kan åbne.',
  sentAs: 'Sendes som',
  actions: 'Seneste handlinger',
  context: 'Browser og skærm',
  outline: 'Sidens opbygning',
  send: 'Send',
  cancel: 'Annuller',
  sending: 'Sender…',
  thanks: 'Tak, vi har fået den. Reference {reference}.',
  newsConfirm: 'Når din mailadresse er bekræftet, skriver vi, når der sker noget med den.',
  newsOn: 'Vi skriver til dig, når der sker noget med den.',
  empty: 'Skriv et par ord først.',
  close: 'Luk',
  capturing: 'Tager et skærmbillede…',
  noCapture: 'Skærmbilledet kunne ikke tages. Du kan stadig sende beskeden.',
  failed: 'Den blev ikke sendt. Tjek din forbindelse, og prøv igen.',
  limited: 'Der er sendt for mange herfra lige nu. Prøv igen om en time.',
  refused: 'Den her side kan ikke sende feedback lige nu.',
  invalid: 'Den blev ikke modtaget. Prøv igen uden skærmbilledet eller med en kortere tekst.',
};

export function strings(locale: string | undefined, overrides?: Partial<Strings>): Strings {
  const lang = (locale ?? (typeof navigator === 'undefined' ? 'en' : navigator.language)).toLowerCase();
  const base = lang === 'da' || lang.startsWith('da-') ? da : en;
  return { ...base, ...overrides };
}

export function format(text: string, values: Record<string, string | number>): string {
  return text.replace(/\{(\w+)\}/g, (_, name: string) => String(values[name] ?? ''));
}
