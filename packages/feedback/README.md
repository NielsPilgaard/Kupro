# @kupro/feedback

A feedback button for any web app. One click takes a screenshot of the page, the reporter marks the spot that goes
wrong, writes a line and can say whether it is a bug or an idea and how important it is, and the report lands as an issue in a Kupro workspace, with the browser, screen size, the last
100 actions and the page's outline attached. Spec: [task 047](../../tasks/047-feedback-widget.md).

![The dialog: the masked screenshot with a marked spot, the description, and what is sent](docs/dialog.png)

| Phone, Danish | Dark | Sent |
|---|---|---|
| ![](docs/dialog-phone-da.png) | ![](docs/dialog-dark.png) | ![](docs/sent.png) |

## Embed it

Add the site in Kupro under Settings → Feedback (or `kupro feedback keys create`): that makes a publishable key
for one project and the sites allowed to send. The key can sit in the page's source. Then paste one line on every
page, just before `</body>`:

```html
<script src="https://app.kupro.dk/feedback/embed.js" data-key="kfb_pub_…" async></script>
```

Kupro serves the widget at `/feedback/` (the web image builds this package), and `embed.js` loads it from beside
itself and sends reports to the same Kupro. The button's look and project come from the key's settings, the language
from the page's `lang`, so the line never changes. Settings → Feedback shows the site as live once the button has loaded
there, and has the steps for WordPress, Shopify and Webflow, a prompt to paste into a coding agent, and a page to send
to whoever edits the site.

In an app with a bundler, use the package instead, which also lets you say who is reporting:

```ts
import { createFeedback } from '@kupro/feedback';

const feedback = createFeedback({
  endpoint: 'https://api.kupro.eu/api/v1/feedback',
  key: 'kfb_pub_…',
  locale: 'da',                                        // en or da; the browser's language by default
  reporter: () => ({ ref: user.id, name: user.name, email: user.email }),
  context: () => ({ appVersion: '2026.12.18', role: user.role }),
  routePattern: () => router.currentRoute.pattern,     // e.g. /:slug/classes/:id
});
```

To serve the build from your own site instead of Kupro, load it as a module:

```html
<script type="module">
  import { createFeedback } from '/assets/feedback/feedback.js';
  createFeedback({ endpoint: 'https://api.kupro.eu/api/v1/feedback', key: 'kfb_pub_…' });
</script>
```

A page has one widget: calling `createFeedback` again replaces the first. The floating button's place, text and
colour come from the key's settings in Kupro, so they change without a redeploy; `trigger`, `position`, `buttonText`
and `accent` passed here win. With `trigger: 'none'` there is no floating button: call `feedback.open()` from your own.

| Option | |
|---|---|
| `endpoint` | The intake, or your own relay (then leave out `key` and add your auth with `headers`). |
| `key` | The publishable key, `kfb_pub_…`. |
| `locale`, `strings` | Language, and any string replaced. |
| `reporter()` | Who reports: `ref`, `name`, `email`, as your app knows them. |
| `context()` | Your own context. `appVersion` has its own field; up to 20 more entries are listed as is. |
| `routePattern()` | The route as a pattern. Without it the widget replaces numbers, UUIDs, keys like `WEB-12`, long tokens and query values in the path. |
| `requestPattern(path)` | A request's path in the action log, after the widget's own replacements: replace what only your app knows to be private, e.g. a tenant's slug. |
| `trigger`, `position`, `buttonText`, `accent` | Override the key's appearance. |
| `theme` | `auto` (default), `light` or `dark`. |
| `headers()` | Extra headers for each report. |
| `onSent(reference)` | Called with the issue's key once filed. |

`createFeedback` returns `{ open, close, destroy, ready }`. The host's CSS can't reach the widget (Shadow DOM); its
colours follow `--kupro-feedback-*` custom properties set on any ancestor, e.g. `--kupro-feedback-acc`. `--kupro-feedback-bottom` moves the floating button up,
above your own bottom bar. Keys pressed in the dialog don't reach the page, so your app's shortcuts stay quiet while
someone types.

## What is sent, and what is not

The reporter can read all of it under "See exactly what is sent" before sending, including who it is sent as and that
the screenshot also goes with nothing hidden to the workspace's Owners.

- **Two screenshots**, rendered from the page (no screen-share prompt). The masked one, which every workspace member
  and agent sees, has the text in fields, editors and anything marked `data-sensitive` replaced with `x` and `0` on a faint
  tint, and
  `data-sensitive` images greyed (icons up to 32 px stay). The raw one is for the workspace's Owners only, in the web app.

  | Masked (members, agents) | Raw (Owners) |
  |---|---|
  | ![](docs/masked.jpg) | ![](docs/raw.jpg) |

- **The last 100 actions**: route patterns, clicks (named by `data-testid`, `aria-label` or role and text), requests
  (method, path pattern, status, time, correlation id), errors (message and top frame; for any other logged value only
  its kind) and breakpoint changes. Never typed text, field values, request or response bodies, and nothing inside
  `data-sensitive`.
- **The page outline**: landmarks, headings, controls, fields by type and label, tables and lists by size, test ids,
  widths and overflow, as compact JSON, so an agent that can't see the screenshot can still reason about the layout.
- **A bug or an idea, and how important**, if the reporter picks them: a `bug` or `idea` label and the issue's priority.
- **The browser**: browser and OS with versions, viewport, pixel ratio, colour scheme, locale, time zone.

Mark your app's personal data with `data-sensitive`, on the element or any ancestor:

```html
<div class="pupil-card" data-sensitive>…</div>
```

An app full of personal data can mark its root instead, and unmark its own texts with `data-sensitive="false"`: menus,
headings, column headers, buttons. The nearest mark decides, for the screenshot, the outline and the action log alike.
Do unmark them, since a page with nothing readable makes a poor bug report. Fields and editors stay hidden either way.

```html
<body data-sensitive>
  <nav data-sensitive="false">…</nav>
</body>
```

Kupro also redacts emails, phone, CPR and card numbers in the description and the log for everyone but Owners.

## Develop

```sh
bun install
bun run dev        # demo/index.html, a stand-in host page, on Vite
bun run test       # Vitest + jsdom
bun run build      # dist/: feedback.js (budget: 15 kB gzip) and the screenshot chunk, loaded on the first click
```

The screenshot library, [modern-screenshot](https://github.com/qq15725/modern-screenshot) (MIT), runs in the browser
and is bundled, so no third party is contacted.
