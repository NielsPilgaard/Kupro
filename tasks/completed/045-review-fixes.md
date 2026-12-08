---
title: 'Task 045: Review fixes: relations, settings shell, sprint dates'
description: >-
  Small fixes from the owner's 2026-12-07 review of existing screens: the add-relation form no longer shows red on
  every issue, a failed relation explains itself next to the input instead of in a toast that stays, personal
  settings keep the sidebar, and the sprints page says, as plain information, when today's date belongs to another
  sprint than the active one. No prototype: small changes to existing screens.
status: 'Done'
phase: 1
depends_on: []
purpose: 'Implementation spec for task 045.'
---

# Task 045: Review fixes: relations, settings shell, sprint dates

## TL;DR

- **Why**: the owner's review on 2026-12-07 found four rough edges on screens that already exist.
- **What**: a neutral add-relation form, inline relation errors, the sidebar on `/settings`, and an info line when a
  sprint's dates and the calendar disagree.
- **Where**: web only: `features/issues/IssuePanel.tsx`, `router.tsx` and the app shell, `features/sprints/`.
- **Not**: auto-starting sprints (the owner keeps manual start, 2026-12-07); the issue panel's layout and the
  relation autocomplete ([task 046](../046-ui-review-prototypes.md)).

## Scope

### 1. Relations: no red unless something is blocked

The add-relation form starts on `blocks`, whose icon is red (`text-bad`), so every issue panel shows red
(`IssuePanel.tsx`, `Relations`).

- The form starts on `relates`, and its picker shows the chosen kind's icon in `text-mute`.
- Existing relation rows keep their colours: red for `blocks`, amber for `blockedBy`.

### 2. Relations: say why adding failed, next to the input

A failed add shows the error toast "Relationen kunne ikke tilføjes", and error toasts stay until dismissed (design
guide). The toast also doesn't say why.

- Show the reason under the form, in `text-sm text-bad`, cleared on the next edit: unknown key, relation to itself,
  already related. Map the API's problem details to i18n keys (EN + DA); fall back to the generic message.
- No toast for this case. The error-toast rule in the design guide stays.

### 3. Personal settings keep the sidebar

`/settings` hangs off `authedRoute`, not `workspaceRoute` (`router.tsx`), so the shell and sidebar disappear.

- Render `/settings` inside the app shell with the sidebar of the last workspace the user visited (the same one the
  root redirect picks). With no workspace yet (fresh account), keep today's bare page.
- The Settings link stays active in the sidebar while on the page.

### 4. Sprint dates: an info line, not a warning

Sprints start and close manually (task 010). When the calendar and the sprints disagree, say so as information, in
neutral tone (`text-mute`, info icon; no red, no amber):

- The active sprint's end date has passed: "Sprint 4 ended on 5 Dec. Close it when you're ready." with a link to
  close.
- No active sprint, and a planned sprint's start date has passed: "Sprint 5 was planned to start on 8 Dec." with
  Start.
- Shown at the top of the sprints page and the sprint board. Computed on the client from the sprint list's dates in the
  workspace's time zone; no API change.

## Done when

- [x] An issue with no relations shows no red in its panel.
- [x] Adding a relation to an unknown key shows the reason under the input and no toast; EN + DA strings.
- [x] `/settings` shows the sidebar; a fresh account without a workspace still reaches it.
- [x] The sprint info line shows for an overdue active sprint and for a planned sprint past its start, in neutral
      tone; Vitest covers the date rule.
- [x] `pwsh scripts/verify.ps1` passes.

## Built (2026-12-08)

- **Workspace for `/settings`**: the first in the workspace list, as the root redirect picks it; the app keeps no
  "last visited" state in the browser. The old "Back to work" link is gone: the sidebar replaces it.
- **Time zone**: a workspace has no time zone of its own, so the sprint rule uses Copenhagen's day, as the time
  registration does ([ADR-021](../../docs/adr/ADR-021-time-registration.md)). The info line replaces the earlier bordered
  "ended N days ago" notice on the active sprint.
