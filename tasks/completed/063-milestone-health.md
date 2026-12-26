---
title: 'Task 063: What is still open for a milestone'
description: >-
  Shows how much work due on or before a milestone is still open, on the plan's milestone markers and feature cards,
  and through a due-date search filter on every surface. Also flags features where only some tasks have a date.
status: 'Done'
phase: 1
depends_on: ['009', '011']
purpose: 'Implementation spec for task 063.'
---

# Task 063: What is still open for a milestone

## TL;DR

- **Why**: plans are often cut by dates, not by features: "this part by the workshop, that part by 1 April, the rest
  later". In a spreadsheet that is a cell colour nobody can query. In Kupro it is a due date on the task, but nothing
  answers "what is still open for the workshop?", and the plan shows no tasks.
- **What**: a `due` search filter; per milestone, the count of open issues due on or before it; a flag on features with
  overdue tasks, and a hint on features where only some tasks have a date.
- **Where**: `Features/Issues/IssueSearch.cs`, `Features/Plan/PlanService.cs`, `web/src/features/plan/PlanPage.tsx`,
  the `kupro` skill. Replaces "Target date past its milestone" under "Not in v1 yet" in
  [delivery-plan.md](../../docs/delivery-plan.md).
- **Not**: linking an issue to a milestone (the due date is the link), milestone burn-down, notifications.

## Scope

### 1. Search

- New key `due` in the query language: `due:<=2027-01-31`, `due:<2027-04-01`, `due:>=…`, `due:none`. Also
  `due:<=milestone:"Workshop"`, resolved to that milestone's date in the issue's project or the workspace. When the
  name matches more than one milestone (two "Workshop"s on different dates), the search fails with an ambiguity error
  that lists each match's date, so the person searches by that date instead.
- Works in the list, the palette, `kupro issue list`, MCP `search_issues` (no new tool; [ADR-001](../../docs/adr/ADR-001-agent-parity.md)).
- Index: `(workspace_id, due_date)` if the query plan needs it ([ADR-010](../../docs/adr/ADR-010-performance-budget.md)).

### 2. Plan

- **Milestone marker**: shows "12 open" when open issues (any type, tasks included) are due on or before it, earlier
  overdue ones included: in the milestone's own project for a project milestone, in the shown projects for a workspace
  milestone. Click → the list filtered with `due:<=` and the same project scope.
- **Feature card** health flag: "1 task overdue" when open tasks are past their due date. The tooltip adds "some tasks
  undated" when the feature has dated and undated open tasks.
- Plan health ([delivery-plan.md](../../docs/delivery-plan.md)) counts both per project with the existing ones.
- `get_plan` returns per milestone `openDue` (count and hours), and per feature its overdue tasks, whether some are
  undated, and the nearest milestone it has open tasks due by; `kupro plan` prints them.

### 3. Web

The marker badge and card flag are small changes to an existing screen, so they had no prototypes (AGENTS.md rule 11).
The issues page behind a milestone's count is a new screen without prototypes: the owner made an exception on 2026-12-26,
because it only shows the existing issue list with the search text above it. EN and DA.

## Choices made while building (2026-12-25)

- **Where a click lands**: a list of the whole workspace at `/w/<workspace>/issues?q=…`, since a workspace milestone spans
  projects and the project page takes no search. It reuses the project list as is and has no menu entry; the filter bar
  is [task 072](../072-list-board-filters.md)'s. The query also names the open states, so the list matches the count.
- **A project's milestone covers that project's issues only**, in search as on the plan. Another project's milestone isn't
  considered when the search names a project, and milestones that share both name and date aren't ambiguous.
- **`due:` also takes `>` and a bare date** (that day). Like the other single filters it can be given once, so a range
  isn't possible yet.
- **`openDue.hours` counts like demand**: a feature's estimate covers its tasks, estimated features cover their epic.
- **Only overdue tasks flag a feature** (changed 2026-12-26, was "3 tasks due by Workshop still open"): on a realistic
  plan that flag was on most features, late or not, and covered cards in the year view. It remains in the API, CLI and MCP.
- **The nearest milestone** is the first one in the horizon that the feature has open tasks due by.
- **The summary view of `get_plan` has no cards**, so per project it gives the two flags as counts in `health`.
- **In epic focus** a milestone still counts its whole scope, not only the epic; the click lists the same issues.
- **Index** `(workspace_id, due_date)`: added because ADR-010 asks for one per filter; not measured.

## Acceptance criteria

- [x] `due:<=milestone:"Workshop"` returns the same issues in the web list, the CLI and MCP.
- [x] A milestone with 12 open issues due before it shows 12; closing one updates it live.
- [x] A feature with overdue tasks carries the flag, one whose open tasks aren't late doesn't; one with dated and undated
      open tasks says "some tasks undated" in its tooltip. A flag never covers a card.
- [x] "Do we make the workshop?" is answerable from `get_plan` alone.

## Testing

- Search parsing: every operator, `none`, unknown milestone, project vs workspace milestone of the same name, two
  milestones of the same name in one project (ambiguity error with both dates).
- Plan: counts per milestone window, canceled and done left out, realtime update.
