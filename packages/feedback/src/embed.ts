// The one-line install (task 047): <script src="https://app.kupro.dk/feedback/embed.js" data-key="kfb_pub_…" async>.
// A classic script, so it can read its own tag: it loads the widget from beside itself and points it at the same
// Kupro. The button's look comes from the key's settings and the language from the page, so the line never changes.
import { embedOptions } from './embedOptions';

const found = embedOptions(document.currentScript, document.documentElement.lang);
if (found) {
  import(/* @vite-ignore */ found.module).then((widget: typeof import('./index')) => widget.createFeedback(found.options));
}
