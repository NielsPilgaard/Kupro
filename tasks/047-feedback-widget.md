---
title: 'Task 047: Feedback widget — screenshot bug reports that land as issues'
description: >-
  A reusable, embeddable feedback button: one click takes a DOM-rendered screenshot (raw and masked), the last 100
  actions and the browser context, then opens a single text field with dictation. The report lands as an issue in a
  Kupro workspace, and the reporter is emailed when its status changes. Kupro's beta testers use it inside Kupro;
  other apps, Skoleoverblikket first, embed the same package.
status: 'In progress'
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
- **Where**: `packages/feedback/` (widget), `Features/Feedback/` (intake, keys, status emails), Kupro's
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
  ([task 036](completed/036-voice-control.md), vendor in [ADR-015](../docs/adr/ADR-015-meeting-agent-vendors.md)). The audio
  is never stored.
- **D4 — Prototype first** (AGENTS.md rule 11): `prototypes/feedback/`, before any `web/` or widget UI code.
- **D5 — No screen-share prompt, no rrweb**: DOM-to-image (`modern-screenshot`, lazy-loaded) and a small action ring
  buffer, as in Skoleoverblikket 45. `getDisplayMedia` confuses non-technical users; rrweb is heavy and records text.
- **D6 — Reports are kept like any other issue** (owner, 2026-12-20): until the issue is deleted, raw screenshot, raw
  description and reporter included. This replaces the spec's 30 and 90 days. Only voice recordings
  ([task 059](completed/059-voice-reports.md)) are deleted on a deadline.

## Progress

**Part 1 built 2026-12-18**: keys, the direct intake and the Owners' copy (§2 direct mode, §4 without the screen).

- `Features/Feedback/`: `FeedbackKey` (`kfb_pub_` + 24 letters and digits, stored as is: publishable, ADR-005
  IMP-008), `FeedbackReport` (raw description, raw screenshot id, mark, reporter) and `Attachment.OwnerOnly`.
- Keys, Owners only: `GET|POST /workspaces/{ws}/feedback/keys`, `PATCH|DELETE …/keys/{id}` (delete revokes) and `kupro
  feedback keys list|create|update|revoke`. Sites are hosts (https assumed) or origins; plain http only on localhost.
  No MCP tool: the list is at its 20-tool cap (ADR-001 IMP-003) and a key is set up once by a person, so the
  operations carry an MCP opt-out.
- Intake, anonymous, key in `X-Kupro-Feedback-Key`: `GET /feedback/config?key=` (the button, cached 5 minutes) and
  `POST /feedback` (201 with the issue key). CORS lets any site ask, since a preflight carries no key; the intake then
  refuses an `Origin` the key doesn't allow (403), an unknown or revoked key (401) and anything past the hourly limits
  (429; `Feedback:ReportsPerAddressPerHour` 30, `…PerKeyPerHour` 300, `…PerReporterPerHour` 10).
- **Screenshots in the report** (a change from the draft's presigned PUTs): both copies are base64 in the JSON, as voice
  reports send audio. A host's site would otherwise need the bucket's CORS, and there are no orphan uploads, confirm
  tokens or 24-hour cleanup. The API checks each image's magic bytes. Without object storage the report is still
  filed, and its body says the screenshot wasn't kept.
- The issue: label `feedback`, filed by the workspace's `feedback widget` agent member (made with the first key, for
  that Owner; a later key takes it over if it was deactivated). The space keeps the name out of reach of agent tokens,
  and like the meeting agent it never counts toward agents per seat. Activity "via feedback widget",
  which a client can no longer claim with `X-Kupro-Client` (only api, web, cli, mcp and voice are taken from it).
  Title from the first line; body: the redacted description, the masked screenshot, the marked spot, "Browser and
  screen" (reporter by name only), "Last actions" as a table and the page outline in a closed `<details>`.
  Redaction: emails, CPR, card and phone numbers (spaces, not dashes, so dates stay). Sites compare in punycode, as
  browsers send them (blåbær.dk).
- Owners' copy: `GET /workspaces/{ws}/feedback/reports/{issue}` (CLI and MCP opt-outs). It and the raw screenshot, an
  `OwnerOnly` attachment, are only for an Owner signed in to the web app (a Keycloak token of the `web` client): an
  API token, the CLI login and MCP get 403 or not found, whatever `X-Kupro-Client` says, since an agent may use them.
- Screenshots are stored first, then the issue, its attachment rows, the report and the key's last use are committed
  in one transaction; if that fails the stored files are deleted again, so no unmasked copy is left without an issue.
  The per-key and per-reporter limits count committed reports, so parallel requests can overshoot them slightly; the
  per-address limiter is exact. An import undo keeps a project a feedback key points at.
- The workspace export (Owners only) includes both tables and the raw files: it is the workspace's own full copy, a
  file rather than an agent's context, so it is the one accepted exception to D2. Importing an export leaves the
  Owner-only files behind, since the import can't keep them Owner-only.

**Part 2 built 2026-12-18**: the widget package, [packages/feedback/](../packages/feedback/README.md) (§1 without
dictation).

- Framework-free TypeScript in a Shadow DOM, one ES module build (npm, or `<script type="module">`): 12 kB gzip, with
  `modern-screenshot` in a chunk loaded on the first click. The build fails past 15 kB. On npm as `@kupro/feedback` since
  2026-12-20 (0.1.0); a `feedback-v<semver>` tag publishes it through trusted publishing. Kupro serving the build from
  its own domain comes with §5.
- `createFeedback({ endpoint, key, locale, strings, reporter, context, routePattern, trigger, position, buttonText,
  accent, theme, headers, onSent })` → `{ open, close, destroy, ready }`. With a key it reads the button from `GET
  /feedback/config` (options win) and hides it for an unknown or revoked key; without one it posts to `endpoint` as is,
  ready for a relay.
- Screenshot: the visible part of the page, rendered twice as JPEG (pixel ratio up to 2, smaller once if a copy would
  pass 5 MB). The masked copy turns the text of fields, editors and `[data-sensitive]` into same-shape filler (`x`,
  `0`) before blurring it, so no original character is in it, and greys `[data-sensitive]` images. If rendering fails
  the dialog says so and the report goes without one.
- Action log, outline and context as specified; paths without a host `routePattern()` replace numbers, UUIDs, keys like
  `WEB-12`, long tokens, emails and query values. Links outside navigation are outlined without their text, lists and
  tables by size and first item.
- Dialog per 01 + 03: masked screenshot first, click or Enter and arrow keys to mark (Delete removes it), "Attach
  screenshot", one text field, "See exactly what is sent", Send (Ctrl+Enter), toast with the issue's reference.
  Focus trap, Escape, focus back to the button; full screen under 640 px; EN and DA.
- CI job `feedback` (lint, typecheck, Vitest, build with the budget) and `scripts/verify.ps1` steps.
- One widget a page (a second `createFeedback` replaces the first: they would undo each other's wrappers). The reporter
  is read when the screenshot is taken and shown under "See exactly what is sent", with a line that the screenshot
  also goes unblurred to Owners. Deadlines: 15 s for the screenshot (then the report goes without one), 2 minutes for
  the POST.
- A lost answer (the connection drops after the intake committed) read as "not sent", so a retry filed a second issue;
  solved in part 6.

**Part 3 built 2026-12-19**: Settings → Feedback (§4's screen, prototype 05 plus appearance), web only, on the part 1
endpoints.

- `/w/:workspace/settings/feedback`, Owners only (the menu shows it to Owners; anyone else is sent to Profile without the
  keys being asked for). Keys as a table (name and `kfb_pub_…` hint, project, sites, last report; revoked keys kept,
  greyed, without actions), the create form (name, project, sites split on commas and spaces, with the matching `kupro
  feedback keys create` line), and the new key shown once with a copy button.
- Edit per key: name, sites and the button: floating on or off (off explains `feedback.open()`), corner, text and an
  own colour (off sends empty, back to the widget's own; on starts from Kupro's accent token). Only changed fields go
  in the PATCH. Revoke asks first: it stops the key's reports at once.
- "Add it to your app": npm and "Without a bundler" (the README's module snippet), with the key (a picker when there
  are several), this server's `/api/v1/feedback` and the page's language filled in. Choices: no "Through your server"
  tab (relay waits for [task 051](051-token-scopes.md)); no status-emails switch (came with part 6).
- Tests: Vitest (`FeedbackSettingsPage.test.tsx`: non-Owner redirect, list, create, refused site, revoke only after
  confirm, only changed fields, floating off, nothing changed) and the E2E flow `feedback-keys` (create, move the
  button, the widget's config follows, revoke → 401).

**Owner review 2026-12-19**: the part 3 screen took too long to read, and installing must not be cumbersome.
Prototypes 06–08 answered both; the owner picked **07, without Tag Manager** (US-owned; it clashes with EU-only).

**Part 4 built 2026-12-19**: Settings → Feedback rebuilt as 07, and the one-line install.

- Overview: one sentence on what the button does, then a card per site (a key, named after its address): a small
  picture of the site with the button in its corner, a status (live and last seen, not seen yet, stopped) and the last
  report. "Add a site" asks only the address and the project; the address is also the first allowed site.
- A site opens on Install (or Button once live): what the site is built with (any website, WordPress, Shopify, Webflow,
  npm), its steps, the one line, a link for whoever edits the site, and a live check that polls every 10 s while
  waiting. Button: floating, corner, text, colour (standard, five token swatches read as `#rrggbb` when picked, or any
  colour) with the picture following, saved together, only what changed. Access: the project (fixed per key, as the
  API has no way to move it), allowed sites as chips (the last can't be removed), and "For developers": the key, the
  CLI line and Stop (asks first).
- **One line**: `<script src="https://<kupro>/feedback/embed.js" data-key="kfb_pub_…" async>`. The web image builds
  `packages/feedback` and nginx serves `dist/*.js` at `/feedback/` with `Access-Control-Allow-Origin: *` (a module
  import is a CORS request; the intake still checks the site) and 5 minutes' cache. `embed.js` (0.4 kB) reads its own
  tag, imports `feedback.js` from beside itself and points it at the same Kupro, with the page's `lang`. Chosen over
  the key in the script's URL (as 07 showed): a static file needs no API route. Not served by the Vite dev server, so
  locally the line works only against the image.
- **Live**: `FeedbackKey.LastSeenAt`, set by `GET /feedback/config` when its Origin is one of the key's sites, at most
  every 10 minutes (one conditional write); in the key responses (REST, CLI JSON).
- **Hand-off page**: `/install/:key?site=…`, public (outside the signed-in layout): the same steps and line.
- **Coding agents** (2026-12-24): "Copy instructions for AI agent" above the steps, here and on the hand-off page,
  copies the install as a prompt for Claude Code, Codex, Cursor and the like.
- Tests: `FeedbackTests.A_key_is_seen_only_when_its_button_loads_on_one_of_its_sites`, the widget's `embed.test.ts`,
  Vitest for the page and the guide (cards and statuses, add and refused address, platforms and hand-off link, live,
  only changed fields, floating off, allowed sites, stop after confirm), E2E flow `feedback-keys` rewritten (add, go
  live through a config request from the site, move the button, stop → 401).
- Not built, by the owner's decision (2026-12-19): **sites asking to be allowed** (an unlisted origin stays refused;
  sites are typed) and 07's **report link** (no hosted form at Kupro).

**Part 5 built 2026-12-20**: Kupro's own button (§5), off until a key is set.

- **One setting, `Feedback:Key`** (`FEEDBACK_KEY`), instead of the spec's `Feedback:Enabled`: the key of a site in the
  operator workspace's Settings → Feedback whose address is this server's. Empty is off. The operator moves, words and
  stops the button there like on any other site. Chosen over a switch plus a workspace slug: a mistyped slug would send
  screenshots of people's workspaces to someone else, a mistyped key sends nothing.
- `GET|POST /api/v1/me/feedback` (people only, no agent or workspace tokens; CLI and MCP opt-outs) relays to the same intake,
  limits and redaction. The reporter is always the session; a `reporter` or `descriptionRedacted` in the body is
  ignored. Reports count per person (10 an hour) and per key, not per address, which colleagues share.
- `web/` loads `/feedback/feedback.js` from its own server when the button is on, so it adds nothing to the bundle. The
  Vite dev server serves it too once `packages/feedback` is built. A key set to "no floating button" shows none in
  Kupro, which has no other button for it.
- **Masking**: everything people write is `data-sensitive` (titles, descriptions, comments, labels, people, projects,
  sprints, milestones, workspace names, toasts, pickers, the palette, imports, the operator pages). The action log has
  route patterns, and `:workspace`, `:project` and `:label` in request paths (new widget option `requestPattern`).
- The button sits above the tab bar and above a page's bottom bar, toasts rise above it, and lists and panels can scroll
  their last row clear of it (`data-clear-corner`). New widget property `--kupro-feedback-bottom`. Keys typed in the
  dialog no longer reach the host's shortcuts.
- **Fixed on the way**: nginx refused a report over 2 MB, so a large screenshot failed in production on every site. The
  two feedback endpoints now take 15 MB.
- The operator seeing this content is a second exception in
  [ADR-013](../docs/adr/ADR-013-seats-billing.md) (Operator).
- Tests: `FeedbackTests` (off without a key, the session is the reporter, a key that doesn't allow this server),
  `OwnFeedback.test.tsx`, the widget's tests, and the E2E flow `own-feedback`: on the beta stack a member of another
  workspace reports, the Owner sees both screenshots and a Member only the masked one; on the main stack a test puts one
  word in every kind of text and fails where it shows outside a marked element.
- Open, for every site: in production the per-address limit probably sees the TLS proxy's address for everyone (Traefik,
  then nginx; ASP.NET Core reads only the last hop), so all sites together get 30 reports an hour. Not checked live.
- **Before turning it on**: the privacy page ([manual step](manual-steps.md#by-task)). A report goes with its issue (D6),
  which can be deleted since [task 060](completed/060-delete-issue.md).

**Part 6 built 2026-12-20**: status emails to the reporter (§3), and a retry that files a report once.

- **Emails**: Received, In progress (also In review), Fixed and Closed, in EN or DA after the widget's language, sent
  through the outbox ([ADR-025](../docs/adr/ADR-025-outbox.md)), so whoever moves a card never waits on a mail server.
  Backlog and Todo send nothing, and no stage is sent twice.
- **Confirm first**: an address the host claims gets one email with a confirm link, and nothing else until its owner
  presses the button there. The link lasts 7 days; at most one such email a day and three ever per address. Confirming
  catches up with what has happened since. The own button (§5) skips this when the person's address is already verified.
- **What an email says**: the site's address and the reference, never the key's name. Anyone can type someone else's
  address, so an email to a claimed address never carries the report's text: words the sender chose. Only a verified
  reporter (the own button, §5) also gets the report's first line, since they wrote it to themselves.
- **Stopping**: a link in every email, for good. Both links open a page with a button, since mail scanners follow
  links. The pages are public: `/feedback-emails/confirm` and `/feedback-emails/stop`.
- **Duplicates** follow the original they end at, and a split issue follows its continuation.
- **The switch** is per key (Access tab, `kupro feedback keys create|update --status-emails`): on for new keys, off for
  keys made before this, until an Owner turns it on. Reports from before this part are never mailed about, and neither
  is an import. Without `Api:PublicUrl` no email is sent, since its links would lead nowhere.
- **The widget** says in its toast whether an email comes. The answer is the same for every claimed address, so it
  doesn't reveal who has reported before.
- **Retries**: the widget sends a submission id, and the intake answers a repeated one with the issue it already filed.
  Changing the text makes it a new report.
- Tests: `FeedbackStatusEmailTests`, `FeedbackEmailsPage.test.tsx`, the widget's tests, and the E2E flow
  `feedback-emails` (report, confirm, fixed, stop).
- **Known limits**: an email staged just before someone presses stop (at most 30 seconds, longer if the mail server is
  down) still goes out. A duplicate linked to an issue after a sprint close split it follows the original, which is
  done, not the continuation.
- **Left open**: the Closed email goes out without the closing comment. Marking a comment for the reporter is new UI on
  the issue page, so it needs a prototype, and only people should be able to do it: an agent that reads an untrusted
  report could otherwise be talked into mailing text out.

**Part 7 built 2026-12-26**: faster, readable screenshots and a kind and priority, after the owner's use on Skoleoverblikket.

- **Speed**: the page is copied once instead of twice, without what is off the screen, and the dialog opens as soon as
  it is copied, while the picture is still being drawn; Send waits until it can be seen. The renderer no longer waits for lazy images further down.
  Measured at 2560 × 1271: 1,500 table rows, or one lazy image below the fold, ran into the 15 s deadline and gave no
  screenshot; now under 2 s and about 0.3 s.
- **Readable**: hidden text is replaced (as before) on a faint tint instead of blurred on top, and icons up to 32 px stay.
  `data-sensitive="false"` unmarks a part of a sensitive block, in the screenshot, the outline and the action log; never
  a field or an editor. This changes D2's and §1's "blurred".
- **Kind and priority**, both optional in the dialog: `kind` (bug, idea) becomes a label beside `feedback`, `priority`
  the issue's priority. The API takes them from any reporter, so a public site's visitors can also say "urgent".
- **Page outline** in the issue is a closed block, as intended: the web app only recognised an import's block and
  showed the outline as text. Issues filed before this are fixed too.
- `@kupro/feedback` 0.2.0. Hosts on npm get this by upgrading; script-tag sites with Kupro's next deploy.

Notifications to the team about new reports: [task 079](079-feedback-notifications.md), built 2026-12-22.

Next, in order: dictation (the widget's mic button), the marked closing comment (prototype first), then relay mode for
other hosts once tokens have scopes ([task 051](051-token-scopes.md)).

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

Endpoints (built shapes in [Progress](#progress); the screenshots travel in the report, not by presigned PUTs):

- `POST /feedback` → description, optional `descriptionRedacted`, optional screenshot (both copies, base64, ≤ 5 MB
  each), optional mark (x and y as fractions 0–1 of the screenshot, drawn on both copies when the issue shows them, as
  in 04), outline, action log, context, reporter. The server derives the object keys; the client never supplies a key,
  workspace or issue id. Creates the issue in the key's project with the `feedback` label, title from the first line of the
  description, and a body that renders context, the action log as a timeline and the outline collapsed. The masked
  screenshot is an ordinary attachment; the raw screenshot is an attachment with `OwnerOnly` visibility (new flag).
- `POST /feedback/transcriptions` → audio (≤ 2 min, ≤ 5 MB) → `{ text }`. Not stored. Its own rate limit. Counts
  against the workspace's AI hours (ADR-013).
- `GET /feedback/reports?reporterRef=` (relay only) → the reporter's reports with their status, so a host can show
  a "My feedback" list.
- Redaction when the host sends no `descriptionRedacted`: emails, phone numbers, CPR-shaped numbers and card-shaped
  numbers in the description and log labels. The host-supplied copy wins when present.
- Rate limits: per key/token, per reporter and per origin, in configuration; 429 ProblemDetails.
- **Retention**: none of its own (D6). A report stays until its issue is deleted.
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
list|create|update|revoke` (update: origins, label, appearance); no MCP tool (see Progress). The reports themselves are issues, so the existing issue commands and
tools read them; `OwnerOnly` attachments are hidden from non-Owners on every surface. The browser intake endpoints
are an explicit opt-out from CLI/MCP: agents file issues directly.

### 5. Kupro dogfoods it

Kupro's `web/` embeds the widget in relay mode through its own API (the signed-in user is the reporter), behind
`Feedback:Key` (built instead of `Feedback:Enabled`, see Progress), on in the beta. Reports go to the operator's own Kupro workspace. Kupro marks its personal-data
components `data-sensitive`.

### 6. Docs

- Amend [ADR-005](../docs/adr/ADR-005-auth-keycloak.md) with publishable intake keys and the `feedback:write` scope.
- Add `modern-screenshot` to the dependency notes, if there are any; it is MIT and runs in the browser, so no
  ADR-006 entry.
- Embed guide in `packages/feedback/README.md`.
- Privacy page: what the widget sends, that a report is kept until its issue is deleted, the status emails, that a host app makes Kupro its sub-processor.

## Prototypes

Open [prototypes/feedback/index.html](../prototypes/feedback/index.html). Every file has Device (desktop, 360 px
phone), Language (EN, DA) and Theme in its bar; the screenshot is a live, masked clone of the page.

| Question | Files | Pick |
|---|---|---|
| Button placement and form | 01 floating button, popover (bottom sheet on a phone) · 02 header button, side sheet with the preview first · 03 edge tab, dialog led by the screenshot with a click-to-mark spot | 01's floating button opening 03's dialog: screenshot first, click to mark the spot (owner, 2026-12-08). Placement configurable per key (§4) |
| The report as an issue (Owner and Member view) | 04 | Confirmed, with 05 (they are complementary, not alternatives) |
| Settings → Feedback: keys, embed snippet, status emails | 05 | Confirmed, plus per-key appearance (§4) |
| Settings → Feedback, simpler: sites instead of keys, one-line install, hand-off link, live check, "asks to be allowed" | 06 guided setup · 07 one card per site (adds a report link) · 08 live preview | 07, without Tag Manager (owner, 2026-12-19); built as part 4. No report link and no "asks to be allowed" (owner, 2026-12-19) |

## Open questions

- Does Skoleoverblikket's data go to hosted Kupro (needs a DPA between the two and a sub-processor listing on
  Skoleoverblikket's side) or to a self-hosted Kupro? Hosted is assumed.
- Floating button default: bottom right; an Owner moves it left or switches it off (host uses its own button) per
  key. Skoleoverblikket uses `trigger: 'none'` from its header.

## Testing

- Widget unit tests (Vitest + jsdom): the action log never records input values or anything in `[data-sensitive]`;
  route patterns replace IDs; masked render blurs inputs; ring buffer caps at 100; the mark is placed by click and by
  keyboard and sent as fractions.
- API integration (`FeedbackTests.cs`): direct report creates an issue with the `feedback` label in the key's project;
  wrong origin → 403; revoked key → 401; a screenshot that isn't the image it claims → 400; a non-Owner cannot list
  or fetch the raw screenshot over REST, and MCP and CLI see only the masked one; redaction strips an email and a
  CPR; relay `descriptionRedacted` is kept as sent; rate limit → 429; a status change queues the reporter email; an unconfirmed
  direct reporter gets none.
- E2E (Playwright): a beta user clicks the feedback button in Kupro, marks a spot, types, sends; the issue appears in the operator
  workspace with both screenshots for the Owner and only the masked one for a Member.
