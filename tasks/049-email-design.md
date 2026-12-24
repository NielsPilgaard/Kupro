---
title: 'Task 049: Styled emails and an operator email preview'
description: >-
  Kupro's own emails (waitlist, beta and member invites, AI, import, export and hours notices) go out as plain text
  with long raw links, which looks unfinished next to the themed Keycloak emails. This task gives them one branded
  HTML layout with a plain-text part, puts links behind buttons, and adds an operator page that previews every email.
status: 'Todo'
phase: 2
depends_on: ['044']
purpose: 'Implementation spec for task 049.'
---

# Task 049: Styled emails and an operator email preview

## TL;DR

- **Why**: the first production emails (2026-12-09) were unstyled text with links that wrap over several lines. An
  invite is often the first thing a person sees of Kupro.
- **What**:
  1. One HTML layout for every app email (logo, heading, text, one primary button, footer), matching the Keycloak email
     theme in `infrastructure/keycloak/themes/kupro/email/`, with a plain-text alternative part.
  2. No raw URL in sight: every link sits behind a button or link text. How long a link is doesn't matter.
  3. An operator page that previews every email kind in both languages with sample data, so we can see how they look
     and how they change over time.
- **Where**: `Features/Email/` (layout, `EmailMessage`, `EmailSender`), each feature's mail builder (`BetaMail` and the
  others that call `outbox.Add`), the operator backoffice (`Features/Operators/`, its web page), `prototypes/email/`.
- **Not**: Keycloak's own emails (already themed), marketing emails, tracking pixels or click tracking.
- **Already in place**: `Features/Email/EmailHtml.cs` makes a plain HTML part from each text body, with links behind a
  button or link text. This task replaces it with the designed layout.

## Scope

1. **Prototypes first** (AGENTS.md rule 11): a few email layouts as HTML in `prototypes/email/`, shown for one invite
   and one notice, in Danish and English, plus the operator preview page. The owner picks; record the picks here
   before any code.
2. **Layout**: one shared layout that every email kind fills (heading, paragraphs, optional button, footer with why the
   person got it). Inline CSS and tables only, as email clients need; colours and type from
   [design-guide.md](../docs/design-guide.md) tokens, resolved at build time, not hard-coded in each template. Works in
   dark mode and without images.
3. **Message shape**: `EmailMessage` gains an HTML body next to the plain-text one; `EmailSender` sends
   `multipart/alternative`. The outbox ([ADR-025](../docs/adr/ADR-025-outbox.md)) stores both, or stores the inputs and
   renders on send; pick the one that keeps a retried email identical.
4. **Links**: each email has at most one primary button; removal and settings links are small footer links with
   text. The HTML part shows no raw URL, not even as a fallback line; the plain-text part keeps the URLs, as it must.
5. **Every kind**: all kinds in `EmailKinds` move to the layout, in both languages ([ADR-011](../docs/adr/ADR-011-i18n.md)).
   Copy follows [branding.md](../docs/branding.md); the wording may stay as it is.
6. **Operator preview**: a page in the operator backoffice listing every email kind. Picking one shows it rendered
   exactly as sent (same layout and builder code, sample data, no outbox row), in Danish or English, light or dark,
   desktop or phone width, with the subject and the plain-text part beside it. A "Send to me" button sends that sample
   to the signed-in operator. Operators only. Parity ([ADR-001](../docs/adr/ADR-001-agent-parity.md)): the preview is
   an API operation with a CLI command and an MCP tool returning subject, HTML and text, so an agent can check an email
   too.
7. **Change over time**: the snapshot tests (below) are the history: each template change shows up as a reviewed diff
   in the PR. No stored versions in the database.

## Acceptance criteria

- Every app email renders in Outlook (web and desktop), Gmail (web and Android) and Apple Mail, light and dark, with
  the button visible and the plain-text part readable on its own.
- No HTML body shows a raw URL.
- The operator preview shows every kind in `EmailKinds`, in both languages; a test fails when a new kind has no sample.
- Snapshot tests of each kind's HTML and text, in both languages.

## Testing

- Unit: the layout renders each kind (snapshot per kind and language); no raw URL in the HTML part.
- Integration: an outbox email goes out as `multipart/alternative` with both parts; the preview endpoint refuses
  non-operators and covers every kind.
- E2E: an operator opens the preview, switches kind and language, and sends a sample to themselves.
- By hand: send every kind to a real Outlook and Gmail inbox from the beta stack.
