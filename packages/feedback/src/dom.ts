export const EDITORS = '[contenteditable]:not([contenteditable=false])';
const FIELDS = `input, textarea, select, ${EDITORS}`;

/** Whether an element is sensitive: the nearest `data-sensitive` on it or around it decides, and `"false"` says no. */
export function isSensitive(el: Element): boolean {
  const mark = el.closest('[data-sensitive]');
  return mark !== null && mark.getAttribute('data-sensitive') !== 'false';
}

/** An element's text without what sits in fields, editors or [data-sensitive]: safe to name a control by. */
export function safeText(el: Element): string {
  // Nothing from inside a field or editor either: that is what someone typed.
  if (isSensitive(el) || fieldOf(el)) return '';
  const copy = el.cloneNode(true) as Element;
  copy.querySelectorAll(`${FIELDS}, [data-sensitive]:not([data-sensitive=false])`).forEach((n) => n.remove());
  return (copy.textContent ?? '').replace(/\s+/g, ' ').trim();
}

/** The field or editor an element is in, if any. */
export function fieldOf(el: Element): Element | null {
  return el.closest(FIELDS);
}

/** A field's label text. Null when it has none. */
export function fieldLabel(el: Element): string | null {
  const id = el.getAttribute('id');
  const escaped = id?.replace(/["\\]/g, '\\$&');
  const label = (escaped && el.ownerDocument.querySelector(`label[for="${escaped}"]`)) || el.closest('label');
  return (label && safeText(label)) || null;
}

/** The text of the elements aria-labelledby names, skipping any that are sensitive. */
export function labelledByText(el: Element): string {
  return (el.getAttribute('aria-labelledby') ?? '')
    .split(/\s+/)
    .map((id) => {
      const target = id ? el.ownerDocument.getElementById(id) : null;
      return target ? safeText(target) : '';
    })
    .filter(Boolean)
    .join(' ');
}
