---
title: 'Task 062: The plan counts remaining work'
description: >-
  The delivery plan's demand leaves out finished work and spreads what is left over the days that are left, so the
  capacity band shows what the team still has to do. The hour budget's Planned keeps counting everything.
status: 'Todo: decide D1 and D2 first'
phase: 1
depends_on: ['011', '058']
purpose: 'Implementation spec for task 062.'
---

# Task 062: The plan counts remaining work

## TL;DR

- **Why**: demand counts every non-canceled estimate, done work included, spread evenly over the card's whole span
  (`PlanService.cs`, `web/src/features/plan/demand.ts`). Half-way through a feature the band still shows its full
  effort, partly in months already past. People who plan in sheets track remaining hours ("in progress, 40 h left")
  and will read Kupro's numbers as wrong.
- **What**: Done issues leave demand; a card's remaining effort is spread over the days from today to its due date.
- **Where**: `Features/Plan/PlanService.cs`, `web/src/features/plan/demand.ts` (same rules both sides, unit-tested),
  [ADR-008](../docs/adr/ADR-008-work-item-model.md) Planning, [delivery-plan.md](../docs/delivery-plan.md).
- **Not**: a "remaining" field on issues, burn-up charts, changing the hour budget's Planned or Logged.

## Decisions to make

- **D1: A feature with its own estimate and some Done tasks.** Options: (a) remaining = own estimate minus the Done
  tasks' effort, never below 0 (proposal); (b) remaining = the not-Done tasks' effort once any task is estimated;
  (c) the own estimate until the feature is Done.
- **D2: Where remaining goes in time.** Options: (a) spread over today → due for cards whose start date is today or
  earlier (state does not matter), the whole span for cards that start later (proposal); (b) keep the whole span and only drop Done effort. Under (a), past months
  show no demand: the band is about what is left.

## Scope

- Demand: Done issues count 0, and Canceled ones too: today demand still counts canceled cards and canceled tasks
  in the task roll-up (only the budget leaves them out), so both paths in `PlanService` and `demand.ts` drop them. The no-double-counting rules stay
  ([ADR-008](../docs/adr/ADR-008-work-item-model.md)).
- Cards: the effort label shows "40 of 120 h left" when some work is done.
- Overdue cards (due in the past, not Done): their remaining effort lands in the current month and the card is
  flagged overdue.
- Budget: Planned keeps counting all estimates, Done included; only the band changes.
- `get_plan` and `kupro plan` return `remainingHours` beside `effort` per card, and demand per month on the new rule.
- Plan cache ([task 030](completed/030-plan-cache.md)): the result now depends on today's date; the cache key gets the
  date. An open plan in the browser refetches when the date changes (Copenhagen midnight), not only on plan or issue
  events, so it never shows yesterday's demand.
- Docs: ADR-008 Planning (what demand counts), delivery-plan.md capacity band.

## Acceptance criteria

- [ ] D1 and D2 are decided and recorded in ADR-008.
- [ ] With the proposals (D1 a, D2 a): a started feature of 120 h with 80 h of tasks Done shows 40 h left, and the
      band counts 40 h from today to its due date. Other picks get their own case in the shared tests.
- [ ] An overdue card's remaining effort is in the current month and the card is marked.
- [ ] Server and client give the same numbers for the same plan (shared test cases).
- [ ] The hour budget's Planned is unchanged by marking tasks Done.

## Testing

- Unit (`demand.test.ts` and its .NET twin): D1 cases, D2 spreading, overdue, Canceled, epics with and without
  estimated features, a date change across a month boundary.
- API: `get_plan` numbers before and after tasks finish; cache keyed by date.
- Web: a plan left open across midnight (fake clock) shows the new day's demand without a reload.
