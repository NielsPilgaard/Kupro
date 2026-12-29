---
title: 'Task 085: One rule for which work counts'
description: >-
  Sprints, the plan and the issue panel each decide for themselves whether canceled work counts, and disagree. One set
  of rules fixes the numbers, and the plan's arithmetic becomes a pure module that is quick to test.
status: 'Done'
phase: 1
depends_on: ['011', '028', '058', '063']
purpose: 'Implementation spec for task 085.'
---

# Task 085: One rule for which work counts

## TL;DR

- **Why**: leads compare these numbers, and two that disagree cost trust in both. A sprint with canceled work can't reach
  100 % on the sprints page while its report says it is done.
- **What**: canceled work counts nowhere. The rule is written once, and the plan's calculation moves out of the 200-line
  query method in `PlanService`.
- **Where**: `Features/Plan/PlanService.cs`, `Features/Sprints/SprintService.cs`, `Features/Issues/IssueService.cs`,
  `Features/Time/TimeService.cs`, `web/src/lib/issues.ts`, `web/src/api/time.ts`.
- **Not**: leaving Done work out of demand ([062](../062-plan-remaining-work.md) builds that on top), or a changed ledger.

## What differs today

| Number | Canceled work | Should be |
|---|---|---|
| Sprint report (the ledger) | Left out | As it is ([ADR-020](../../docs/adr/ADR-020-sprint-close-burndown.md)) |
| Sprint total on the sprints page, CLI and MCP | Counted | Left out |
| Plan: the hour budget's Planned | Left out | As it is ([ADR-008](../../docs/adr/ADR-008-work-item-model.md)) |
| Plan: demand per month | Counted | Left out: ADR-008 counts both the same way |
| Issue panel: sum of the sub-issues | Counted | Left out ([066](../066-list-table-mode.md) needs it too) |

## Scope

- One place for "closed" (Done or Canceled) and "counts" (not Canceled), usable inside EF queries. The inline copies in
  Issues, Sprints, Plan and Time use it. The web's two identical functions become one.
- The plan's calculation takes rows and today's date and returns the plan: counted effort, epics covered by their
  features, months, budget, health and what is open by each milestone. `PlanService` only reads the rows and caches.
- Budget and demand use the same roll-up, not two.
- `demand.ts` stays, since dragging needs an instant answer. The .NET and TypeScript tests read the same JSON cases.
- ADR-008's Planning section says in one line that canceled work counts nowhere.

## Acceptance criteria

- [x] A sprint with 40 h done and 10 h canceled shows 100 % on the sprints page, and the same total in its report, the CLI
      and MCP.
- [x] Canceling a dated feature takes its hours out of the plan's demand; so does canceling a task under a feature
      without its own estimate.
- [x] The issue panel's sub-issue sum leaves canceled ones out.
- [x] The plan answers within its latency budget ([ADR-010](../../docs/adr/ADR-010-performance-budget.md)), with no more
      queries than today.

## Testing

- The plan's calculation as fast table tests, without a database: canceled cards and tasks, epics with and without
  estimated features, loose tasks, milestones. `PlanTests` keeps the query, cache and access cases.
- Sprint totals with canceled work through the API.

## Built

- **The rule**: `IssueRules.IsClosed` and `Counts` for code, `Open` and `Counting` for queries (`Features/Issues/Issue.cs`).
  A test checks that each pair agrees for every state. The import's copies use it too; the web has `isClosed` only.
- **The plan**: `PlanCalculation.Calculate` (rows and today in, plan out), tested in `PlanCalculationTests`. One grouped
  query reads all tasks where three did before, so the plan makes up to two queries fewer.
- **Shared cases**: `web/src/features/plan/demand.cases.json`, read by `demand.test.ts` and `PlanCalculationTests`. A
  change to it runs the .NET and the web jobs in CI.
- **Speed**: the latency test's tasks now have an epic and a due date, the worst case for the grouped query. On those
  10,000 issues, a plan after a write takes 29 ms p50 (26 before; the runs vary more than that).

Choices the spec left open:

- Plan health leaves canceled cards out. Otherwise every canceled card would now be reported as "without effort".
- A canceled feature's open tasks add no hours, as the hour budget already did. They still count, hours too, as open work due by a
  milestone, because the search behind that number lists them.
- Only hours changed. The number of issues in a sprint, and "3 of 4 done" on an issue and a plan card, still include
  canceled issues.
