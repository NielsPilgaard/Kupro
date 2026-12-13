---
title: 'Task 058: Project hour budget'
description: >-
  An optional hour budget per project, such as 11,000 hours over five years, compared with planned and logged hours.
  API, CLI, MCP and the web UI are built; the budget in the Kupro export import is left.
status: 'In progress'
phase: 1
depends_on: ['011', '034']
purpose: 'Implementation spec for task 058.'
---

# Task 058: Project hour budget

## TL;DR

- **Why**: many customer projects are sold as a fixed number of hours over a period. Teams need to see whether the work
  fits.
- **What**: an optional budget per project: hours, and a first and last day if there is a period. The plan shows it next
  to planned hours, an even pace and, for Owners, logged hours. What counts is in
  [ADR-008](../docs/adr/ADR-008-work-item-model.md) Planning; who sees logged hours is in
  [ADR-021](../docs/adr/ADR-021-time-registration.md).
- **Status**: API, CLI, MCP and web done (2026-12-13). Left: the import of a Kupro export keeps the budget.

## Scope

- **API**: `PUT` and `DELETE /projects/{key}/budget`. The budget is on the project, its use on each project in the plan.
- **CLI**: `kupro budget set`, `kupro budget clear`; `kupro plan` and `kupro project get` show it.
- **MCP**: `set_capacity` takes a `budget`, `get_plan` returns it. No new tool (ADR-001 IMP-003).
- **Web**: set, change and remove the budget, and see its use, in the project's row on the plan. EN and DA. Guests see it
  but can't change it.

## Decisions

- **Prototype** (owner, 2026-12-13): [01 In the plan](../prototypes/project-budget/01-in-the-plan.html), over a budgets page
  and project settings.

## Acceptance criteria

- [x] A project has no budget until someone sets one, and it can be changed and removed.
- [x] Planned hours cover the whole project, not only the plan's horizon, and count nothing twice.
- [x] Only Owners get logged hours, also when the plan comes from the cache.
- [x] CLI and MCP can do what the API can.
- [x] The owner has picked a prototype, recorded above.
- [x] The web app sets, changes and removes a budget and shows its use, in English and Danish.
- [ ] A Kupro export imported into another workspace keeps the budget (the export has it, the import ignores it).

## Out of scope

- Money, hourly rates and invoicing.
- Warnings by email when a budget runs low, and blocking work past it.
- Several budgets per project, or a budget split per year.
