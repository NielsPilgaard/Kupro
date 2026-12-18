---
title: 'Task 070: One sprint across projects, with a project filter'
description: >-
  The sprints page shows a sprint across every project that runs it, with a project filter, instead of one project
  at a time. Draft from QA on 2026-12-18: proposes a view over the per-project sprints (no model change); the owner
  decides D1 and the screen is prototyped first.
status: 'Todo: decide D1, then prototypes'
phase: 1
depends_on: ['010', '028']
purpose: 'Implementation spec for task 070.'
---

# Task 070: One sprint across projects, with a project filter

## TL;DR

- **Why**: QA on 2026-12-18: sprints are per project only, and teams that work across projects in the same sprint
  want to see the whole sprint and filter it by project. The sprints page shows one project at a time, picked by
  tabs (`SprintsPage.tsx`, `?project=`).
- **What (proposal)**: a sprint view that joins the sprints of several projects that belong to one sprint group,
  with a multi-select project filter, on the sprints page, the sprint board and the sprint report.
- **Where**: `Features/Sprints/` (a grouped list), `web/src/features/sprints/`, the CLI's and MCP's sprint lists.
- **Not**: changing where sprints live ([ADR-008](../docs/adr/ADR-008-work-item-model.md) OQ-4: per project in v1)
  unless the owner picks D1 B.

## Open question (for the owner)

- **D1: A view, or workspace sprints?**
  - **A (proposal): a view over per-project sprints, joined by an explicit group.** A sprint gets an optional
    group id; sprints that share it are shown as one sprint. Matching names and dates alone are not proof: two
    teams can pick the same ones by chance. The import sets the group for the sprints it makes per project
    ([ADR-019](../docs/adr/ADR-019-import.md) Sprints), and a person can join sprints that match by name and dates,
    after confirming which projects belong. Starting or closing a group acts on each project's sprint, with one
    confirmation that lists them. One nullable column, no ADR change; renaming one sprint keeps the group.
  - **B: workspace-level sprints.** A sprint belongs to the workspace and holds issues from any project. A clean
    model, but it reverses ADR-008 OQ-4, changes the sprint ledger, the burndown, capacity and the import, and needs
    a new ADR.
  - Either way, a team that plans one project at a time sees no difference.

## Scope (with D1 A)

- `GET …/sprints?group=true` (or a new endpoint) returns sprint groups: name, dates, state, and the projects with
  their sprint ids. Without `project`, the list already spans all projects (`SprintsController.List`).
- The sprints page lists groups; a project filter (multi-select, in the URL) narrows the board, the totals and the
  burndown. "Add a sprint" can create the same sprint in several projects at once, as one group. Sprints that
  match by name and dates but have no group are offered for joining; nothing joins without a confirmation.
- The sprint report and burndown sum over the selected projects' sprints.
- CLI and MCP: `kupro sprint list --all-projects` and the same option on `list_sprints` (ADR-001).
- Prototypes in `prototypes/sprints-across-projects/` (rule 11): at least the grouped list with the filter, and the
  board with a project column or swimlanes. The owner's pick is recorded here first.

## Acceptance criteria

- [ ] D1 decided; a prototype picked and recorded.
- [ ] A sprint that runs in three projects shows as one, and the filter narrows it to one or two.
- [ ] Starting and closing a grouped sprint acts on each project's sprint; carry-over stays per project.
- [ ] Parity on REST, CLI and MCP; the sprint page stays within the latency budget
  ([ADR-010](../docs/adr/ADR-010-performance-budget.md)).

## Testing

- Integration: grouping by group id, two unrelated sprints with the same name and dates staying apart, joining
  after confirmation, a renamed sprint staying in its group, the import setting the group, start and close of a
  group, tenancy.
- Playwright: open a sprint with two projects, filter to one, the board and totals follow.
