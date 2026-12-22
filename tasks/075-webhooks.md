---
title: 'Task 075: Outbound webhooks'
description: >-
  A workspace admin registers HTTPS endpoints that get a signed JSON event when issues, comments and sprints change,
  delivered through the outbox with retries. The base for the Git and helpdesk integrations (076 to 078) and for
  customers who wire Kupro to their own tools. Draft: D1 to D4 need the owner first.
status: 'Todo: decide D1 to D4 first'
phase: 1
depends_on: ['012', '044']
purpose: 'Implementation spec for task 075.'
---

# Task 075: Outbound webhooks

## TL;DR

- **Why**: customers want Kupro to tell their other tools when work changes: a helpdesk ticket, a chat channel, a
  deploy script. With webhooks and the REST API they can connect Zendesk, Herodesk or anything else themselves before
  there is a native integration, and 076 to 078 reuse the same event layer instead of each building their own.
- **What**: webhook endpoints per workspace (URL, events, secret), a signed `POST` per event, sent and retried through
  the outbox ([ADR-025](../docs/adr/ADR-025-outbox.md)) as a new `webhook` type, a delivery log, and a test
  button. REST, CLI and MCP ([ADR-001](../docs/adr/ADR-001-agent-parity.md)).
- **Where**: new `Features/Webhooks/` (entity, service, controller, outbox handler), the places that already raise
  realtime events (`Features/Realtime/RealtimeEvents.cs`) and activity entries, `Kupro.Cli`, `KuproTools.cs`,
  Settings → Webhooks in `web/`.
- **Not**: inbound webhooks (each integration owns its own), filters beyond event type and project, payload
  templates, non-HTTPS targets.

## Open questions (proposals, for the owner)

- **D1: v1 or after?** [product.md](../docs/product.md) lists webhooks under "After v1". **Proposal**: move them into
  v1 as P2, because 076 to 078 need them and customers can integrate a helpdesk without waiting for a native one.
- **D2: Vendor policy.** A webhook URL sends customer data to a server the customer picked, possibly outside the EU.
  **Proposal**: like workspace AI connections, the target is the customer's processor, not Kupro's vendor. Add one
  line to [ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md)'s TL;DR, and show "This sends issue data to the address
  above" when an endpoint is added.
- **D3: Events.** **Proposal**: `issue.created`, `issue.updated` (with the changed fields, old and new),
  `issue.deleted`, `comment.created`, `sprint.started`, `sprint.closed`. One event per change, not per field.
- **D4: Who may manage them?** **Proposal**: workspace admins only; an agent token needs the admin scope from
  [051](051-token-scopes.md) once that exists.

## Scope (with the proposals)

- `WebhookEndpoint` (`WorkspaceId`, URL, event types, optional project filter, secret, enabled, created by). The
  secret is shown once and stored encrypted like the outbox payloads.
- Each event is staged in the outbox in the same transaction as the change. The handler `POST`s JSON with
  `X-Kupro-Event`, `X-Kupro-Delivery` (id, for deduplication) and `X-Kupro-Signature` (HMAC-SHA256 of the body with the
  secret). Timeout 10 s; any non-2xx is retried on the outbox schedule.
- An endpoint that fails for 3 days in a row is disabled, and the workspace admins get an email.
- A delivery log per endpoint: last 30 days, status code, duration, redelivery. Each entry keeps the event as sent
  (id and body, `changes` included, encrypted like the outbox payloads), so a redelivery sends the same event even
  after the outbox row is gone or the issue changed again.
- SSRF guard: HTTPS only, no private, loopback or link-local addresses, checked again after DNS resolution.
- Payloads: the issue as REST returns it, plus `changes` for updates. The API docs list them, with a signature
  check example.
- CLI: `kupro webhook list|add|remove|test|deliveries`. MCP: one `manage_webhooks` tool.
- The per-event outbox cost fits the latency budget ([ADR-010](../docs/adr/ADR-010-performance-budget.md)): staging
  is one insert per enabled endpoint, never an HTTP call in the request.

## Acceptance criteria

- [ ] D1 to D4 decided and recorded here; ADR-006 updated if D2 is A.
- [ ] Endpoints are managed on REST, CLI, MCP and the web.
- [ ] An issue change reaches a registered endpoint with a valid signature; a 500 is retried, and a redelivery from
  the log arrives with the same delivery id.
- [ ] A URL that resolves to a private address is refused.
- [ ] An endpoint failing for 3 days is disabled and the admins are emailed.

## Testing

- Integration: register, deliver to a test receiver, signature, retry, disable, the SSRF guard, tenancy (another
  workspace's endpoint never gets an event).
- Vitest: Settings → Webhooks, the delivery log.
