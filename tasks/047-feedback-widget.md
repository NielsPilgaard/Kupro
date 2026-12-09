---
title: 'Task 047: Feedback widget — screenshot bug reports that land as issues'
description: >-
  A reusable, embeddable feedback button: one click takes a DOM-rendered screenshot (raw and masked), the last 100
  actions and the browser context, then opens a single text field with dictation. The report lands as an issue in a
  Kupro workspace, and the reporter is emailed when its status changes. Kupro's beta testers use it inside Kupro;
  other apps, Skoleoverblikket first, embed the same package.
status: 'Todo'
phase: 1
depends_on: ['040']
purpose: 'Implementation spec for task 047.'
---

# Task 047: Feedback widget — screenshot bug reports that land as issues

## TL;DR

- **Why**: beta testers and starter schools hit bugs and rarely report them, and when they do they can't say which
  browser or what they clicked. A button that captures that for them gets us the reports and keeps us in touch.
  Kupro is an issue tracker, so the reports belong in Kupro, where agents can triage them.
- **What**: an npm package (`@kupro/feedback`, also as a script tag) that captures context and posts to a Kupro intake
  endpoint, which creates an issue with a `feedback` label. The raw screenshot is visible to workspace Owners only;
  members, the CLI and MCP see the masked copy. The reporter gets email updates on status changes.
- **Where**: `packages/feedback/` (widget), `Features/Feedback/` (intake, keys, retention, status emails), Kupro's
  own `web/` embeds the widget.
- **Not**: AI triage or fix PRs (agents can already read the issues over MCP; a later task), two-way conversation with
  the reporter, webhooks, session replay.
- **Origin**: generalises Skoleoverblikket task 45 (`tasks/feedback/45-feedback-capture.md` there), which keeps only
  its app-specific parts and embeds this widget.

## Decisions (owner, 2026-12-08)

- **D1 — Kupro owns it**: one generic widget plus intake in Kupro, not one per app.
- **D2 — Two copies**: the raw screenshot and raw description are visible to workspace Owners only. Everyone else,
  and every agent surface, sees the masked screenshot and the redacted description.
- **D3 — Dictation in v1**: a mic button, transcribed by the same path as voice dictation
  ([task 036](036-voice-control.md), vendor in [ADR-015](../docs/adr/ADR-015-meeting-agent-vendors.md)). The audio
  is never stored.
- **D4 — Prototype first** (AGENTS.md rule 11): `prototypes/feedback/`, before any `web/` or widget UI code.
- **D5 — No screen-share prompt, no rrweb**: DOM-to-image (`modern-screenshot`, lazy-loaded) and a small action ring
  buffer, as in Skoleoverblikket 45. `getDisplayMedia` confuses non-technical users; rrweb is heavy and records text.

## Scope

### 1. Widget (`packages/feedback/`)

Framework-free TypeScript, rendered in a Shadow DOM so host CSS can't break it and it can't break the host. Its own
tokens follow [design-guide.md](../docs/design-guide.md); the host can override colours through CSS custom properties.
EN and DA strings built in, every string overridable ([ADR-011](../docs/adr/ADR-011-i18n.md)).

```ts
const feedback = createFeedback({
  endpoint: 'https://api.kupro.eu/feedback',   // or the host's own relay, see §2
  key: 'kfb_pub_…',                            // direct mode only
  locale: 'da',
  reporter: () => ({ ref, name, email }),      // optional
  context: () => ({ appVersion, role, plan }), // free-form, host-specific
  routePattern: () => '/:slug/klasser/:id',    // so IDs never reach the report
  trigger: 'floating' | 'none',                // 'none': host calls feedback.open() from its own button
  position: 'bottom-right' | 'bottom-left',    // floating only
});
```

- **Appearance from Settings**: in direct mode the widget reads its key's appearance (trigger, position, label,
  accent; §4) from a small cacheable `GET /feedback/config`, so an Owner changes it without redeploying the host.
  Options passed to `createFeedback` win. In relay mode the host passes them.

- **Action log**: a ring buffer of 100 entries started at `createFeedback`. Route patterns (never IDs or query
  values), clicks (`data-testid`, else aria-label, else role + visible text), `fetch`/XHR (method, path with IDs
  replaced, status, duration, correlation id header if present), errors (`console.error`, `onerror`,
  `unhandledrejection`: message + top frame, truncated), breakpoint changes. Never typed text, input values or
  response bodies; nothing inside `[data-sensitive]`.
- **Screenshot**: taken before the panel opens. Two renders: raw, and masked (text of `input`, `textarea`,
  `[contenteditable]` and `[data-sensitive]` blurred, `img[data-sensitive]` greyed).
- **DOM outline**: compact JSON of landmarks, headings, buttons, links, form fields (type + label), tables (headers +
  row count), testids, widths and an overflow flag. Text from UI chrome only. Lets text-only agents reason about
  layout bugs.
- **Context**: user agent parsed to OS + browser + versions, viewport, device pixel ratio, colour scheme, locale,
  time zone, URL (route pattern), app version, the host's `context()`.
- **Panel** (owner's pick: 01's floating button opening 03's dialog): a centred modal dialog with a scrim and focus
  trap, full screen on a phone. It leads with the masked screenshot, large, with an "Attach screenshot" toggle (on).
  One click on the screenshot marks the spot that goes wrong (optional; a second click moves it). With the keyboard,
  the focused screenshot takes Enter to place the mark in the centre and the arrow keys to move it. Below it: one text
  field ("What did you do, and what did you expect to happen?"), mic button (≤ 2 min, visible timer, text appended),
  one line saying what is sent, Send → thank-you toast. Keyboard and screen-reader usable; testids on every control.
- **Size**: the core bundle stays under 15 kB gzip; the screenshot library loads on click.
- **Distribution**: published to npm, and served as a script-tag build from Kupro's own domain (no third-party CDN,
  [ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md)).

### 2. Intake (`Features/Feedback/`)

Two ways in:

- **Direct**: the browser posts with a publishable key (`kfb_pub_…`). The key only creates feedback in one project,
  only from its allowed origins (CORS), and is rate-limited. Reporter identity is what the host claims, so direct
  reports get **no** status emails unless the reporter confirms their address by a link in the first email.
- **Relay**: the host's backend forwards the report with a workspace API token that has the `feedback:write` scope.
  The host can redact first (it knows its own personal data, Kupro doesn't), and its reporter identity is trusted.
  Skoleoverblikket uses this mode.

Endpoints (shapes final in the build; follow `Attachments/` for presign + confirm):

- `POST /feedback/uploads` → a draft id and presigned PUTs for the raw and masked screenshot. The server derives the
  object keys; the client never supplies a key, workspace or issue id. Confirm tokens are signed, short-lived and
  bound to (key or token, draft id, object key).
- `POST /feedback` → description, optional `descriptionRedacted`, optional mark (x and y as fractions 0–1 of the
  screenshot, drawn on both copies when the issue shows them, as in 04), outline, action log, context, reporter, draft id,
  confirm tokens. Creates the issue in the key's project with the `feedback` label, title from the first line of the
  description, and a body that renders context, the action log as a timeline and the outline collapsed. The masked
  screenshot is an ordinary attachment; the raw screenshot is an attachment with `OwnerOnly` visibility (new flag).
- `POST /feedback/transcriptions` → audio (≤ 2 min, ≤ 5 MB) → `{ text }`. Not stored. Its own rate limit. Counts
  against the workspace's AI hours (ADR-013).
- `GET /feedback/reports?reporterRef=` (relay only) → the reporter's reports with their status, so a host can show
  a "My feedback" list.
- Redaction when the host sends no `descriptionRedacted`: emails, phone numbers, CPR-shaped numbers and card-shaped
  numbers in the description and log labels. The host-supplied copy wins when present.
- Rate limits: per key/token, per reporter and per origin, in configuration; 429 ProblemDetails.
- **Retention**: raw screenshots and the raw description are deleted 30 days after the issue is closed or 90 days
  after creation, whichever is first; uploads that never became a report go after 24 hours. Masked copies stay with
  the issue.
- **Tenancy**: everything carries `WorkspaceId` ([ADR-009](../docs/adr/ADR-009-multi-tenancy.md)). The anonymous
  intake resolves the workspace from the key, never from the request body.

### 3. Status emails to the reporter

Through the outbox. Received (on create), In progress (issue moves to an in-progress state), Fixed (done), Closed
(cancelled, with the closing comment if the owner marks it for the reporter). EN/DA, one unsubscribe link. A
duplicate follows its original.

### 4. Settings, CLI and MCP

Workspace settings → Feedback: create and revoke keys (project, allowed origins, label), set each key's appearance
(floating button on or off, bottom right or left, button text, accent colour), see the embed snippet, switch status
emails on or off. The appearance section is new since prototype 05: a small addition to that screen, built from 05's
patterns. Parity ([ADR-001](../docs/adr/ADR-001-agent-parity.md)): `kupro feedback keys
list|create|update|revoke` (update: origins, label, appearance) and matching MCP tools. The reports themselves are issues, so the existing issue commands and
tools read them; `OwnerOnly` attachments are hidden from non-Owners on every surface. The browser intake endpoints
are an explicit opt-out from CLI/MCP: agents file issues directly.

### 5. Kupro dogfoods it

Kupro's `web/` embeds the widget in relay mode through its own API (the signed-in user is the reporter), behind
`Feedback:Enabled`, on in the beta. Reports go to the operator's own Kupro workspace. Kupro marks its personal-data
components `data-sensitive`.

### 6. Docs

- Amend [ADR-005](../docs/adr/ADR-005-auth-keycloak.md) with publishable intake keys and the `feedback:write` scope.
- Add `modern-screenshot` to the dependency notes, if there are any; it is MIT and runs in the browser, so no
  ADR-006 entry.
- Embed guide in `packages/feedback/README.md`.
- Privacy page: what the widget sends, retention, that a host app makes Kupro its sub-processor.

## Prototypes

Open [prototypes/feedback/index.html](../prototypes/feedback/index.html). Every file has Device (desktop, 360 px
phone), Language (EN, DA) and Theme in its bar; the screenshot is a live, masked clone of the page.

| Question | Files | Pick |
|---|---|---|
| Button placement and form | 01 floating button, popover (bottom sheet on a phone) · 02 header button, side sheet with the preview first · 03 edge tab, dialog led by the screenshot with a click-to-mark spot | 01's floating button opening 03's dialog: screenshot first, click to mark the spot (owner, 2026-12-08). Placement configurable per key (§4) |
| The report as an issue (Owner and Member view) | 04 | Confirmed, with 05 (they are complementary, not alternatives) |
| Settings → Feedback: keys, embed snippet, status emails | 05 | Confirmed, plus per-key appearance (§4) |

## Open questions

- Package name and npm scope: is `@kupro` free?
- Does Skoleoverblikket's data go to hosted Kupro (needs a DPA between the two and a sub-processor listing on
  Skoleoverblikket's side) or to a self-hosted Kupro? Hosted is assumed.
- Floating button default: bottom right; an Owner moves it left or switches it off (host uses its own button) per
  key. Skoleoverblikket uses `trigger: 'none'` from its header.

## Testing

- Widget unit tests (Vitest + jsdom): the action log never records input values or anything in `[data-sensitive]`;
  route patterns replace IDs; masked render blurs inputs; ring buffer caps at 100; the mark is placed by click and by
  keyboard and sent as fractions.
- API integration (`FeedbackTests.cs`): direct report creates an issue with the `feedback` label in the key's project;
  wrong origin → 403; revoked key → 401; a confirm token from key A is rejected under key B; a non-Owner cannot list
  or fetch the raw screenshot over REST, and MCP and CLI see only the masked one; redaction strips an email and a
  CPR; relay `descriptionRedacted` is kept as sent; retention deletes raw objects and the raw description after the
  deadline and orphans after 24 hours; rate limit → 429; a status change queues the reporter email; an unconfirmed
  direct reporter gets none.
- E2E (Playwright): a beta user clicks the feedback button in Kupro, marks a spot, types, sends; the issue appears in the operator
  workspace with both screenshots for the Owner and only the masked one for a Member.
