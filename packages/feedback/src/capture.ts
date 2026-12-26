// Loads the code that takes the screenshot, on the first click, and gives up on it in time.

import type { Screenshot } from './screenshot';

/** Gives up on a render that hangs (a stalled video, say): the report then goes without a screenshot. */
export const CAPTURE_DEADLINE_MS = 15_000;

/** Renders the visible part of the page. `exclude` leaves the widget out. `onCopied` is called once the page is copied:
 * from then on it may change, while the copy is still being drawn. */
export function capture(exclude: (node: Node) => boolean, onCopied?: () => void): Promise<Screenshot> {
  const page = window.location.href;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const deadline = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new Error('screenshot timed out')), CAPTURE_DEADLINE_MS);
  });
  const shot = import('./screenshot').then(({ render }) => render(page, exclude, onCopied));
  return Promise.race([shot, deadline]).finally(() => clearTimeout(timer));
}
