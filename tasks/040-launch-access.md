---
title: 'Task 040: Trials, free access and the operator backoffice'
description: >-
  Hosted Kupro launches without payment. Build the 30-day trial lifecycle (read-only, then deletion), free access the
  operator grants by hand, the 1-agent-per-seat cap, and an operator backoffice over API, CLI and web to see
  workspaces and manage their access. Implements the launch, agent and operator decisions in ADR-013, and sets up
  the separately licensed `ee/` folder (ADR-007) that holds most of it.
status: 'Todo'
phase: 1
depends_on: ['003', '017', '018']
purpose: 'Implementation spec for task 040.'
---

# Task 040: Trials, free access and the operator backoffice

## TL;DR

- **Why**: hosted Kupro opens with no checkout ([ADR-013](../docs/adr/ADR-013-seats-billing.md) "Launch without
  payment"). A workspace is on its trial or has free access; we need to see who is using Kupro and hand out access.
- **What**: workspace access state, trial expiry with emails, free-access grants, the agent cap, and an operator
  role with a backoffice (API, CLI, then web after a prototype pick).
- **Where**: the first code in `ee/` ([ADR-007](../docs/adr/ADR-007-licensing.md)). The core gets seams with
  "unlimited" defaults; `ee/` holds the lifecycle, the cap value and the operator.
- **Not**: checkout, invoices, payment webhooks, Alunta or Stripe. That is the billing task (ADR-013 OQ-5).

## Scope

### Core and `ee/`

- **`ee/` setup**: [`ee/LICENSE`](../ee/LICENSE) and the README and CONTRIBUTING notes are in (2026-11-30, a draft
  the owner reviews). `ee/src/Kupro.Ee/` references `Kupro.Api`, never
  the reverse; pick how hosted Kupro loads it (ADR-007 IMP-005) and say why in the PR. Its tests go in
  `ee/tests/Kupro.Ee.Tests/`; CI builds and tests with and without `ee/`.
- **In the core**: an `IEntitlements` seam (access state, agent cap, which AI allowance applies) whose default says
  `free`, no cap and today's AI rule (task 017: the seat allowance when `MeetingAgent:Budget` has a `EuroPerHour`, no limit
  when it isn't, so self-hosted stays unlimited); the read-only filter, `WorkspaceResponse.access`, the SPA banner, the agent
  count check and the "agents: n of m" display, all driven by the seam. Nothing in the core names a trial date.
- **In `ee/`**: everything below that stores or decides access: its own tables through its own `DbContext` and
  migrations (no `ee` columns on core entities), the expiry and deletion jobs and their emails, the
  `IEntitlements` implementation, and the operator's service, controller, MCP tools and web screens.

### Access state

- An `ee` table keyed by workspace with `TrialEndsAt` (creation + 30 days) and `FreeAccessUntil` (null = none, a
  far-future sentinel or a separate flag for open-ended; pick one and say why in the PR). One `ee` migration.
- Pure rule `WorkspaceAccess.Resolve(workspace, now)` → `Trial`, `Free`, `ReadOnly` or `PendingDeletion`, unit-tested.
  Free access wins over an expired trial. Without `ee/`, or with `ee/` but no `Access` configuration, the core's
  default resolves to `Free`.
- **Read-only**: every write in a workspace returns 403 `workspace_read_only`, checked in two places and not per
  endpoint: a filter beside `WorkspaceAccessFilter` for REST (and so the CLI), and `McpWorkspace.EnterAsync` for MCP
  tools, which bypass MVC filters. Read or write is stated explicitly, never inferred from the minimum role (the
  `comment` tool writes as a Guest; `imports` only reads as an Owner): REST treats every method but GET and HEAD as
  a write, with an attribute for the few POSTs that only read; every MCP `EnterAsync` call passes read or write, per
  action for tools that do both. Reads and export (task 016) keep working. The SPA shows a banner with the
  end date and a contact link, and hides write controls.
- **Deletion**: 30 days after the trial ends, the workspace and its files are deleted by a background job, which
  re-resolves access right before deleting and deletes only `PendingDeletion` (free access granted at any point
  stops it), and only once the deletion notice for the current date was sent at least 7 days earlier, so a shortened
  date never deletes without notice. Emails to Owners and billing members ([task 018](completed/018-members-billing-access.md)) 7 days and
  1 day before the trial ends, at read-only, and 7 days before deletion. EN/DA templates
  ([ADR-011](../docs/adr/ADR-011-i18n.md)).
- **Changed dates**: notices are computed from the current dates on each run, never scheduled ahead, and deduplicated
  per (workspace, notice, date it refers to). Moving the trial end or the free-access end re-arms every notice for
  the new date; notices sent for the old date are not repeated or withdrawn. Free access ending uses the same
  read-only and deletion steps, counted from its end date.
- **AI allowance**: trials get the trial allowance (2 h in total, ADR-013 "Meeting agent usage"); free access gets the
  seat allowance. Replace the "trial's own allowance comes with billing" stand-in in `MeetingBudget.cs`.
- `WorkspaceResponse` gains `access` (`trial` / `free` / `readOnly` / `pendingDeletion`) and the relevant date.

### Agent cap

- `Members:AgentsPerSeat` (1 on hosted), read by the `ee` `IEntitlements`; the core default is no cap.
- `EnsureAgentMemberAsync` refuses a *new* agent member once active agents ≥ seats × cap; the token request returns
  409 `agent_cap_reached` with the cap in the body. Existing agents keep working. Reactivating an agent counts too.
- Members page and `kupro member list` show "agents: n of m".

### Operator

- Keycloak realm role `kupro-operator`, given by hand in the admin console (a manual step; add it to the realm file
  for local dev with one seeded operator user). Not a workspace role; an operator has no access to workspace routes
  unless they are also a member.
- `[Operator]` attribute guards `/api/v1/operator/*`. Agent tokens never pass it, even an operator's.
- Endpoints:
  - `GET operator/workspaces`: paged, filter by access state and search by name or owner email. Per row: name, slug,
    created, owners, seats, guests, agents, access state and dates, AI spend this month, last activity.
  - `GET operator/workspaces/{slug}`: the same plus the access history.
  - `POST operator/workspaces/{slug}/trial` `{ endsAt }`: extend (or shorten) a trial. A date before today is
    refused (400); the same goes for a free-access `until` or end date.
  - `POST operator/workspaces/{slug}/free-access` `{ until?, note }`: grant; `DELETE` ends it (from a date, with the
    notice email).
- Reads cross tenants: query with `IgnoreQueryFilters([TenantFilter])` in one `OperatorService`, with the comment
  ADR-009 asks for. Counts and metadata only: no issue, comment, file or meeting content is ever returned.
- Every operator write goes to an `OperatorAction` row (who, what, when, workspace, note) and to the workspace's
  activity as "Kupro changed this workspace's access", so owners see it.
- **CLI**: `kupro operator workspace list|show|extend-trial|grant-free|end-free`. **MCP**: read tools only
  (list, show); writes are an explicit opt-out ([ADR-001](../docs/adr/ADR-001-agent-parity.md)), like other
  consequential operator actions.
- **Web**: `/operator` in the SPA, shown only to operators; its screens live in `ee/web/` and the SPA builds without
  them. The CLI commands are thin HTTP clients and stay in the core CLI. Prototype first (AGENTS.md rule 11):
  `prototypes/operator/`, 2–3 options; the owner's pick is recorded here before any `web/` code.

### Site and sign-up

- Sign-up creates a trial workspace as today; nothing asks for a card.
- The pricing section on the site: no buy or subscribe button. What it shows (prices with "paid plans later", or only
  the trial and "get in touch") is the owner's call; record it here.

## Acceptance

- [ ] `WorkspaceAccess.Resolve` unit tests: trial, expired, free open-ended, free until a past date, no `Access` config.
- [ ] With `ee/` deleted, the solution and SPA build and the core tests pass (a CI job); every workspace is `free`.
- [ ] A read-only workspace: writes return 403 over API, CLI and MCP; reads and export work (integration tests).
- [ ] A test walks every REST operation and MCP tool action and checks its read/write mark: `comment` add is a
      write for a Guest, `imports` is a read for an Owner.
- [ ] Expiry and deletion emails sent once per notice and date, again after the operator moves a date
      (time-provider tests); deletion removes files, skips a workspace given free access meanwhile, and waits
      7 days after the deletion notice when a date was shortened; past dates from the operator are refused.
- [ ] Trial workspaces draw from the trial AI allowance; free-access ones from the seat allowance.
- [ ] Agent cap: the second agent in a one-seat workspace gets 409; existing agents keep working after a seat leaves.
- [ ] Operator endpoints: 403 for non-operators and for agent tokens (tests).
- [ ] No operator response contains workspace content (test asserts the DTO shape).
- [ ] Every operator write leaves an `OperatorAction` row and an activity entry.
- [ ] CLI commands and MCP read tools in the parity test.
- [ ] Prototype pick recorded; `/operator` built to it; E2E: operator grants free access, the workspace's banner goes.
- [ ] The owner has reviewed `ee/LICENSE`.
- [ ] Deploy runbook: the operator role step and any new parameter (`Members:AgentsPerSeat`, `Access:*`).
