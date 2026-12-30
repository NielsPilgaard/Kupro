---
title: 'Task 092: Fast search in large workspaces again'
description: >-
  A search that matches nothing, or an issue key, takes over 400 ms with 100,000 issues, against a budget of 100 ms. The
  check for imported keys stops Postgres from using its indexes. Look those keys up first.
status: 'Done'
phase: 1
depends_on: ['009', '023']
purpose: 'Implementation spec for task 092.'
---

# Task 092: Fast search in large workspaces again

## TL;DR

- **Why**: searching for a key or for something that isn't there reads every issue in the workspace, so it gets slower as
  the workspace grows. Teams that import years of issues feel it most.
- **What**: find the issues that have the text as an old key in a query of its own, then match on their IDs.
- **Where**: `ListAsync` in `src/Kupro.Api/Features/Issues/IssueService.cs`, `PerfBudgetTests`,
  [ADR-010](../../docs/adr/ADR-010-performance-budget.md) IMP-004.
- **Not**: new indexes, a search engine, or any change to what search finds or how it ranks.

## Cause

ADR-010 IMP-004 brought a search without matches down to 3 ms at 100,000 issues. The import framework (#24, 2026-11-14)
then let search find an issue by its old key, with a subquery inside the filter:

```csharp
|| db.IssueAliases.Any(a => a.IssueId == i.Id && (a.Alias == text.Trim() || a.Alias == key))
```

The other conditions each have an index, and Postgres can combine them. It can't do that with a subquery that depends on
the row. `SearchScaleTests` would have caught it, but it runs only when asked for, and the 10,000 issues in
`PerfBudgetTests` stay under the budget.

Measured with `SearchScaleTests` on 2026-12-29 and 2026-12-30 (debug build, on a laptop). "Tried" is `main` with the
lookup moved out of the filter and nothing else changed; the test then passes:

| p50 ms on 100,000 issues | `main` | Tried |
|---|---:|---:|
| `q=zzzqqqxx` (no match) | 413 | 4 |
| `q=CORE-1` (a key) | 422 | 5 |
| The other five queries | 10 to 22 | 8 to 21 |

## Scope

- Look up the issue IDs for the alias once, before the search, and use the list in both the filter and the ranking. The
  same expression is in both today. Decisions already work this way (`inDecisions`,
  [task 091](../091-reviewable-specs.md)).
- An old key still ranks first, like a Kupro key, and never finds an issue in another workspace.
- A test in the normal run that fails if a condition stops the indexes from being used again: the query plan for a search
  without matches has no sequential scan of `issues`. It needs enough analyzed rows for the planner to prefer the
  indexes, so `PerfBudgetTests`, which already seeds 10,000, is the place to start.
- ADR-010 IMP-004: the rule that every condition in the search filter must be able to use an index, and the new numbers.

## Acceptance criteria

- [x] `SearchScaleTests` passes at 10,000 and 100,000 issues.
- [x] The new test fails when the subquery is put back.
- [x] Search gives the same results in the same order as before, for text, a Kupro key and an old key.

## Testing

- `Kupro.Tests.exe -explicit only -class Kupro.Tests.Features.SearchScaleTests -showLiveOutput`: about a minute, needs
  Docker and a quiet machine.
- The existing search and old-key tests, unchanged.

## Built

- **Lookup first**: `ListAsync` reads the IDs of the issues with the old key (at most two) before the search, for the
  filter and the ranking.
- **Measured** on 2026-12-30: 6 ms without matches and 9 ms for a key at 100,000 issues. All numbers:
  [ADR-010](../../docs/adr/ADR-010-performance-budget.md) IMP-004.
- **Tests**: `SearchTests` covers an old key's rank, spelling, filters and tenant isolation.

Choices that differ from the spec:

- The new test counts the rows read from `issues` instead of looking for a sequential scan. With the subquery, Postgres
  read all of them through the index on the workspace, so the check as specified passed on the slow code.
- It is in `SearchScaleTests`, in the normal run, with 30,000 issues copied in SQL. The 10,000 in `PerfBudgetTests` are
  too few: reading them all is then the cheapest plan with or without the fix.
