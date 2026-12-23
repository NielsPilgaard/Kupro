---
title: 'Task 079: Feedback notifications — hear about new reports'
description: >-
  When the feedback button files a report, Kupro notifies the site's list of addresses, by default the Owner who added
  the site. Email is the only channel for now; the model and the screen are named Notifications so SMS or a chat such
  as Matrix can join later. Any address can be added and confirms by a link before it gets anything. How often is
  configurable: each report, once a day, or off. Per site, on a Notifications tab (prototype 09).
status: 'In progress'
phase: 1
depends_on: ['047']
purpose: 'Implementation spec for task 079.'
---

# Task 079: Feedback notifications — hear about new reports

## TL;DR

- **Why**: a report lands as an issue, but nobody notices until they open Kupro. Whoever runs a site wants to hear
  about a report when it arrives, often in a shared inbox (support@) without a Kupro account.
- **What**: per site, a list of addresses notified about each report: each report, once a day, or off. Email only
  for now.
- **Default**: on. A new site's list holds the Owner who adds it. Existing sites get the Owner who created the key.
- **Confirmation**: any typed address gets one confirm message and nothing else until someone there presses the
  button. The adding Owner's own Kupro address is already verified (Keycloak), so it needs none.
- **Where**: `Features/Feedback/` (notification targets, sending through the outbox), Settings → Feedback → a site's
  Notifications tab, `kupro feedback notifications`.
- **Not**: other channels (see [Later](#later-other-channels)), Kupro's own in-app notifications, the reporter's
  status emails (047 part 6, unchanged).

## Decisions (owner, 2026-12-22)

- **D1 — Email by default**, with a choice of who gets it.
- **D2 — Generic addresses, 1..***: any address, not only workspace members, and each confirms first.
- **D3 — Per site** (prototype 09): each site has its own list on a Notifications tab.
- **D4 — Named Notifications**, not Emails: SMS, Matrix and the like may come later. Email only now.
- **D5 — What a report email says**: the site, the reference, a link to the issue and the report's first line
  (redacted as the masked copy, at most 120 characters, plain text, never links). No screenshot. The first line is
  words an anonymous sender chose, but the recipients were chosen by the workspace and confirmed, unlike part 6's
  claimed reporter addresses, and without it a shared inbox without a Kupro account learns nothing.
- **D6 — Owners only** edit the list, like the rest of Settings → Feedback.

## Scope

### 1. Model

- `FeedbackNotifyTarget` (tenant-owned, `WorkspaceId`): `KeyId`, `Channel` (enum, only `Email` now), `Address`
  (lower-cased for email), language (the adding Owner's, EN or DA), confirm token hash, `ConfirmSentAt`,
  `ConfirmsSent`, `ConfirmedAt`, `StoppedAt`, `AddedById`, `CreatedAt`. Unique on (key, channel, address). At most
  20 per site.
- On `FeedbackKey`: `Notify` = `Each | Daily | Off` (default `Each`), and `NotifyAtUtc`. One setting for the site, not per channel, until
  a second channel shows that it needs one.
- Reuse part 6's confirm and stop mechanics (`FeedbackContact`): 7-day link, one confirm message a day and three ever
  per address and site, pages with a button (mail scanners follow links). Extend the public pages rather than adding
  new ones; the token says which kind it is.
- **Pre-confirmed**: the adding person's own address when Keycloak says it is verified. Nobody else's, not even a
  workspace member's: the member did not ask for it.
- Stopped is for good for that site. "Ask again" sends a new confirm message (counts toward the three).
- Migration: every existing key gets `Notify = Each` and its creator as a confirmed target, if their address is
  verified.

### 2. Sending

- On intake commit, stage one outbox message per confirmed target ([ADR-025](../docs/adr/ADR-025-outbox.md)); never on
  the request path. Sending goes through a per-channel sender, so a new channel is a new sender, not a new pipeline.
- **Each**: one message a report. Past 20 in an hour per site, the rest go into one summary at the end of the hour,
  so a flood (300 reports an hour per key is allowed) can't flood an inbox.
- **Daily**: at the time the site picks (`NotifyAtUtc`, default 07:00 UTC), the reports since the last one, nothing on
  a quiet day. The tab takes the time on the browser's clock and stores UTC (owner, 2026-12-23), so where clocks
  change, the email moves an hour with summer time until someone sets it again.
- Imports send nothing. Without `Api:PublicUrl` nothing is sent (links would lead nowhere), as in part 6.
- Email: subject `New report on {site}: {ref}`; body per D5; the footer says an Owner of {workspace} added the address,
  with the stop link. EN and DA ([ADR-011](../docs/adr/ADR-011-i18n.md)).

### 3. API, CLI, MCP

- `GET|POST /workspaces/{ws}/feedback/keys/{id}/notifications`, `DELETE …/notifications/{tid}`,
  `POST …/notifications/{tid}/resend`; `PATCH …/keys/{id}` takes `notify` and `notifyAtUtc`. Body: `{ channel: "email", address }`;
  `channel` defaults to `email`.
- `kupro feedback notifications list|add|remove|resend --site <key>` and `kupro feedback keys update --notify
  each|daily|off --notify-at 07:00` (UTC).
- MCP: opt-out, as for keys (047 part 1: the list is at its cap and a person sets this up once). So an MCP-only agent
  can still point people the right way, add one clause to the MCP server instructions (`McpSetup.Instructions`):
  feedback sites and their notifications have no tool; they are in Settings → Feedback or `kupro feedback`. Keep it
  short: every agent pays for it.
- Responses never return the token; states are `confirmed`, `waiting`, `stopped`.

### 4. UI

Prototype 09: a site's **Notifications** tab, between Button and Access. How often (each report, once a day, off), the
Email list with states (confirmed, waiting with "Send again", stopped with "Ask again"), add and remove, and previews
of the report and confirm emails. Each site card says who is notified. The "Add a site" form says the Owner is
notified. No placeholders for future channels.

### 5. Docs

- Privacy page: notification emails to the team and what they contain.
- 047's Progress links here.

## Built (2026-12-22)

Everything in Scope is built: model and migration, sending (Each, the hourly summary, Daily), REST, CLI
(`kupro feedback notifications list|add|remove|resend`, `--notify` on `keys create|update`), the MCP opt-out and its
Instructions clause, the Notifications tab, the card line and the "Add a site" note, and EN and DA. Tests as in
[Testing](#testing).

- **Left**: the privacy text, in 047's [manual step](manual-steps.md#by-task) for turning the button on, which now
  also covers these emails.
- **Choices** (owner to check):
  - Removing an address keeps its row (`RemovedAt`), so adding it again can't reset a stop or the three confirms.
  - The 20-a-site limit for Each counts per UTC clock hour; the summary goes out after the hour ends.
  - `{site}` in subjects is the first allowed origin's host, else the site's name.
  - A notification token starts with `n.`, so the public confirm and stop pages show the team wording, not the
    reporter's.
  - The add form shows the API's error (in the Owner's language), not the browser's own email check.
  - The mail previews use sample report text; the workspace and the Owner's name are real.

## Later: other channels

Not in this task; each is its own task. A vendor must pass [ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md) first:

- **SMS**: an EU gateway; costs money per message, so it needs a limit and a place in pricing.
- **Matrix**: an open, federated protocol; Kupro posts to a room the workspace picks, as a bot user on an EU
  homeserver or the customer's own.

## Prototypes

Open [prototypes/feedback/index.html](../prototypes/feedback/index.html). Built on 07, the screen as shipped.

| Question | Files | Pick |
|---|---|---|
| Where the list lives | 09 a tab per site · 10 one list under the site cards, each address picks its sites · 11 one list, a site may have its own | **09** (owner, 2026-12-22), named Notifications |

## Testing

- Integration (`FeedbackNotifyTests`): a new key lists its creator as confirmed; an added address gets one confirm
  message and no report email until confirmed; confirming then stopping; resend limits; Off sends nothing; the 21st
  report in an hour goes into the summary; Daily stages one email; a non-Owner gets 403; another workspace's target is
  invisible (tenancy); parity test sees the MCP opt-out.
- Vitest for the tab; E2E: add an address, confirm through the page, file a report, the email is staged.
