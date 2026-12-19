/**
 * Presses that leave the issue panel open although they land outside it: overlays (dialogs, pickers, menus, the
 * palette, toasts), anything that opens an issue itself (rows and cards switch the panel instead), and marked spots.
 */
const keepOpen = [
  'dialog',
  '[role="dialog"]',
  '[role="listbox"]',
  '[role="menu"]',
  '[role="status"]',
  '[cmdk-root]',
  '[aria-haspopup]',
  '[data-key]',
  '[data-keep-panel]',
  'a[href*="issue="]',
].join(',');

/**
 * Whether a pointer press on `target` closes the issue panel (task 068): only a press on the page column
 * (`[data-page]`) outside the panel does, and not while the panel has an open popover or list, or unsaved text.
 */
export function closesPanel(target: EventTarget | null, panel: Element | null): boolean {
  if (!(target instanceof Element) || !panel || panel.contains(target)) return false;
  if (!target.closest('[data-page]') || target.closest(keepOpen)) return false;
  return !panel.querySelector('[aria-haspopup][aria-expanded="true"], [role="combobox"][aria-expanded="true"], [data-unsaved]');
}
