---
title: 'Task 041: Trial lifecycle and free-access end'
description: >-
  When paid plans open, new hosted workspaces start on a 30-day trial that turns read-only, then is deleted, with
  emails before each step; free access gets an end date that runs the same steps. Adds access state to the
  workspace, the read-only guard over REST, CLI and MCP, and the operator's trial and free-access actions. Moved out
  of task 040 when hosted Kupro chose a private beta (ADR-013).
status: 'Todo'
phase: 1
depends_on: ['040']
purpose: 'Implementation spec for task 041.'
---

# Task 041: Trial lifecycle and free-access end

## TL;DR

- **Why**: hosted Kupro launches as a free private beta ([ADR-013](../docs/adr/ADR-013-seats-billing.md) "Private
  beta"), with no trial. When paid plans open, a new workspace gets the 30-day trial, and the operator needs to be
  able to end a beta workspace's free access with notice.
- **What**: workspace access state, trial expiry and deletion with emails, the read-only guard, free-access dates,
  and the operator's trial and free-access actions.
- **When**: starts once paid plans have a date (ADR-013 OQ-5), alongside the billing task. Nothing here runs during
  the beta.
- **Where**: the main codebase ([ADR-024](../docs/adr/ADR-024-licensing-fsl.md)), on the `IEntitlements` service
  task 040 adds. Without `Access` configuration, as when self-hosted, every workspace is `Free`.

## Scope

### Access state

- A table keyed by workspace with `TrialEndsAt` (creation + 30 days) and `FreeAccessUntil` (null = none, a
  far-future sentinel or a separate flag for open-ended; pick one and say why in the PR). One migration, which
  gives every workspace task 040 created during the beta open-ended free access.
- Pure rule `WorkspaceAccess.Resolve(workspace, now)` → `Trial`, `Free`, `Paid`, `ReadOnly` or `PendingDeletion`, unit-tested.
  Free access wins over an expired trial. Without `Access` configuration it resolves to `Free`.
- **Subscribed workspaces**: `Resolve` also takes whether the workspace has an active subscription (false until the
  billing task adds subscriptions) and returns `Paid`, which wins over trial and free access, so a paying workspace
  never turns read-only or pending deletion from its trial ending. Read-only for an unpaid subscription is the
  billing task's state, driven by its webhooks ([ADR-013](../docs/adr/ADR-013-seats-billing.md)); it uses the same
  `workspace_read_only` check below, and the deletion job never deletes a workspace with a subscription.
- `IEntitlements` gains the access state; task 040's workspace-creation gate gives way to "a new workspace starts on
  its trial" once `Access:TrialsOpen` is set.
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
- `WorkspaceResponse` gains `access` (`trial` / `free` / `paid` / `readOnly` / `pendingDeletion`) and the relevant date.

### Operator

On task 040's operator surface:

- `POST operator/workspaces/{slug}/trial` `{ endsAt }`: extend (or shorten) a trial. A date before today is
  refused (400); the same goes for a free-access `until` or end date.
- `POST operator/workspaces/{slug}/free-access` `{ until?, note }`: grant; `DELETE` ends it (from a date, with the
  notice email).
- The workspace list filters by access state and shows the dates; the detail shows the access history.
- Every write leaves an `OperatorAction` row, as in task 040.
- **CLI**: `kupro operator workspace extend-trial|grant-free|end-free`. **MCP**: an explicit opt-out
  ([ADR-001](../docs/adr/ADR-001-agent-parity.md)), like task 040's other operator writes.
- **Web**: the actions on `/operator`'s workspace view, to the prototype picked in task 040.

### Site

- The CTA goes back to "Start a free trial", the beta page closes (or points at sign-up), and the pricing page and
  terms describe the trial and the paid plans. Beta workspaces are told ahead, by email, that they stay free.

## Acceptance

- [ ] `WorkspaceAccess.Resolve` unit tests: trial, expired, free open-ended, free until a past date, no `Access` config, and
      a subscribed workspace after its trial ends (`Paid`; the deletion job skips it).
- [ ] Beta workspaces resolve to `Free` after the migration.
- [ ] A read-only workspace: writes return 403 over API, CLI and MCP; reads and export work (integration tests).
- [ ] A test walks every REST operation and MCP tool action and checks its read/write mark: `comment` add is a
      write for a Guest, `imports` is a read for an Owner.
- [ ] Expiry and deletion emails sent once per notice and date, again after the operator moves a date
      (time-provider tests); deletion removes files, skips a workspace given free access meanwhile, and waits
      7 days after the deletion notice when a date was shortened; past dates from the operator are refused.
- [ ] Trial workspaces draw from the trial AI allowance; free-access ones from the seat allowance.
- [ ] Operator writes: 403 for non-operators and agent tokens; each leaves an `OperatorAction` row.
- [ ] CLI commands in the parity test, MCP opt-outs recorded.
- [ ] Deploy runbook: any new `Access:*` parameter.
