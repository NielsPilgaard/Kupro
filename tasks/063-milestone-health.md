---
title: 'Task 063: What is still open for a milestone'
description: >-
  Shows how much work due on or before a milestone is still open, on the plan's milestone markers and feature cards,
  and through a due-date search filter on every surface. Also flags features where only some tasks have a date.
status: 'Todo'
phase: 1
depends_on: ['009', '011']
purpose: 'Implementation spec for task 063.'
---

# Task 063: What is still open for a milestone

## TL;DR

- **Why**: plans are often cut by dates, not by features: "this part by the workshop, that part by 1 April, the rest
  later". In a spreadsheet that is a cell colour nobody can query. In Kupro it is a due date on the task, but nothing
  answers "what is still open for the workshop?", and the plan shows no tasks.
- **What**: a `due` search filter; per milestone, the count of open issues due on or before it; a flag on feature
  cards with open work due by a milestone, and on features where only some tasks have a date.
- **Where**: `Features/Issues/IssueSearch.cs`, `Features/Plan/PlanService.cs`, `web/src/features/plan/PlanPage.tsx`,
  the `kupro` skill. Replaces "Target date past its milestone" under "Not in v1 yet" in
  [delivery-plan.md](../docs/delivery-plan.md).
- **Not**: linking an issue to a milestone (the due date is the link), milestone burn-down, notifications.

## Scope

### 1. Search

- New key `due` in the query language: `due:<=2027-01-31`, `due:<2027-04-01`, `due:>=…`, `due:none`. Also
  `due:<=milestone:"Workshop"`, resolved to that milestone's date in the issue's project or the workspace. When the
  name matches more than one milestone (two "Workshop"s on different dates), the search fails with an ambiguity error
  that lists each match's date, so the person searches by that date instead.
- Works in the list, the palette, `kupro issue list`, MCP `search_issues` (no new tool; [ADR-001](../docs/adr/ADR-001-agent-parity.md)).
- Index: `(workspace_id, due_date)` if the query plan needs it ([ADR-010](../docs/adr/ADR-010-performance-budget.md)).

### 2. Plan

- **Milestone marker**: shows "12 open" when open issues (any type, tasks included) are due on or before it, earlier
  overdue ones included: in the milestone's own project for a project milestone, in the shown projects for a workspace
  milestone. Click → the list filtered with `due:<=` and the same project scope.
- **Feature card** health flag: "3 tasks due by Workshop still open" for the nearest milestone with open work, and
  "some tasks undated" when the feature has dated and undated open tasks.
- Plan health ([delivery-plan.md](../docs/delivery-plan.md)) lists both flags with the existing ones.
- `get_plan` returns per milestone `openDue` (count and hours) and the card flags; `kupro plan` prints them.

### 3. Web

A small change to an existing screen (marker badge, card flag), so no prototypes (AGENTS.md rule 11). EN and DA.

## Acceptance criteria

- [ ] `due:<=milestone:"Workshop"` returns the same issues in the web list, the CLI and MCP.
- [ ] A milestone with 12 open issues due before it shows 12; closing one updates it live.
- [ ] A feature with open tasks due before the next milestone carries the flag; one with dated and undated open tasks
      carries "some tasks undated".
- [ ] "Do we make the workshop?" is answerable from `get_plan` alone.

## Testing

- Search parsing: every operator, `none`, unknown milestone, project vs workspace milestone of the same name, two
  milestones of the same name in one project (ambiguity error with both dates).
- Plan: counts per milestone window, canceled and done left out, realtime update.
