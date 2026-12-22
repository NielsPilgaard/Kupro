---
title: 'Task 078: Helpdesk integrations: Herodesk, then Zendesk'
description: >-
  A support agent escalates a helpdesk ticket to a Kupro issue from inside the helpdesk, and the issue's status
  flows back to the ticket, the same loop as the feedback widget (047). Herodesk first (Danish, owner 2026-12-22),
  then Zendesk. Draft: D1 to D3 need the owner, and Herodesk is contacted about its API.
status: 'Todo: decide D1 to D3; contact Herodesk'
phase: 1
depends_on: ['047', '075']
purpose: 'Implementation spec for task 078.'
---

# Task 078: Helpdesk integrations

## TL;DR

- **Why**: in teams with support, most bugs arrive as helpdesk tickets. Today someone copies the ticket into the
  tracker by hand and forgets to tell the customer when it is fixed. Kupro already does that loop for the feedback
  widget (047: report → issue → status email to the reporter); a helpdesk is the same loop with the ticket as the
  reporter. Herodesk is Danish, which fits the brand and can bring customers; Zendesk is the larger market.
- **What**: a helpdesk connection per workspace; an issue created from a ticket, or a ticket linked to an issue
  (from Kupro, or from the helpdesk if D2 picks a sidebar app); a ticket link on the issue; status changes written back to the ticket as an internal note (and, on request, a
  public reply). Several tickets can link to one issue, and the count shows how many customers it affects.
- **Where**: new `Features/Helpdesk/` (connection, ticket links, provider-neutral rules, one adapter per helpdesk),
  the issue panel, Settings → Integrations, `Kupro.Cli`, `KuproTools.cs`.
- **Not**: syncing ticket conversations into Kupro, two-way field sync, SLA tracking, other helpdesks (Freshdesk,
  Intercom) until a customer asks.

## Open questions (proposals, for the owner)

- **D1: Vendor policy.** Zendesk is American. **Proposal**: a helpdesk the customer connects is their processor, not
  Kupro's vendor (as in 075 D2). Kupro reads the ticket subject, the first message and the requester's name, and writes
  back status notes. The connect screen says that data goes to the helpdesk the customer picked.
- **D2: Where the button lives.** **A (proposal)**: start with no helpdesk-side app. Support pastes a ticket link
  into Kupro ("New issue from ticket"), or sets up the helpdesk's own trigger to call the REST API; status goes back
  through the helpdesk API. **B**: a sidebar app inside the helpdesk (Zendesk Apps Framework, Herodesk's app system if it
  has one). B is the better experience but means building and listing an app per helpdesk.
- **D3: What goes back to the ticket?** **Proposal**: an internal note when the issue goes to `inProgress` and to
  `done`. A public reply to the customer only on `done`, off by default, with the closing comment 047 marks for the
  reporter.
- **D4: Order. Decided (owner, 2026-12-22)**: Herodesk first, then Zendesk. The owner contacts Herodesk about its API
  and a partnership ([manual step](manual-steps.md#by-task)).

## Research before building

- Herodesk (asked directly, see D4): is there a public REST API, how does a customer get a token, does it support
  internal notes and webhooks, and does it have an app or sidebar system? A partnership is a possible sales channel.
- Zendesk: API token or OAuth app, the ticket comment API (public or private), the Apps Framework for D2 B.

## Scope (with D2 A)

- `HelpdeskConnection` (`WorkspaceId`, provider, base URL, encrypted token, enabled) and `TicketLink` (`WorkspaceId`,
  issue, provider, ticket id, URL, subject, requester name, status, linked by).
- "New issue from ticket": paste a ticket URL, Kupro fills title and description from the ticket and links it. The same
  on REST, CLI (`kupro issue create --from-ticket <url>`) and MCP (`create_issues` takes a `ticket` property).
- Status notes are sent through the outbox with the webhook layer from 075, so a helpdesk outage only delays them:
  a note still failing a day after it was written is given up, alerted and shown on the operator page, where an
  operator retries it ([ADR-025](../docs/adr/ADR-025-outbox.md), "Given up: the operator decides"). The outbox deletes every row 30 days after it was written, so a note not retried by then is lost.
- The issue panel shows linked tickets with their status and a "+N customers" count on cards with more than one.
- Requester names are personal data: deleted with the link, and a ticket link is not exported to other workspaces.

## Acceptance criteria

- [ ] D1 to D4 decided and recorded here; Research done for the first helpdesk.
- [ ] A ticket pasted into Kupro becomes a linked issue on web, REST, CLI and MCP.
- [ ] Moving the issue to `done` adds an internal note to the ticket; a helpdesk outage delays it and doesn't lose it
      while it is retried within 30 days (see [Scope](#scope-with-d2-a)).
- [ ] Two tickets on one issue show as two linked tickets and "+1 customers" on the card.

## Testing

- Unit: ticket URL parsing per provider, which state changes send a note.
- Integration: recorded helpdesk API responses, the outbox retry, tenancy.
- A live run against a sandbox account per helpdesk (manual step).
