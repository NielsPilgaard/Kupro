---
title: 'Task 087: One place decides what a change refreshes in the web app'
description: >-
  Every web mutation lists by hand which cached queries to refetch, and the lists disagree. One module knows what each
  kind of change affects, for the app's own changes and for realtime events.
status: 'Todo'
phase: 1
depends_on: ['007', '012', '034']
purpose: 'Implementation spec for task 087.'
---

# Task 087: One place decides what a change refreshes in the web app

## TL;DR

- **Why**: when the realtime connection is down, a person's own change leaves other views old. Logging time never refreshes
  the plan, so an Owner sees old logged hours against a project's hour budget even when realtime works.
- **What**: one module maps a change (an issue, a sprint, the plan, time, a meeting) to the queries it affects. Mutations
  and realtime events both report to it.
- **Where**: `web/src/api/issues.ts`, `realtime.ts`, `time.ts`, `meetings.ts`, `voice.ts`,
  `web/src/features/plan/PlanPage.tsx`, `web/src/features/sprints/`.
- **Not**: another cache library, offline support, new realtime events.

## What refetches today after an issue changes

| Change | Lists | The issue | Sprints | Plan |
|---|---|---|---|---|
| Realtime event | Yes | Yes | Yes | Yes |
| Update | Yes | Yes | No | No |
| Move on the board | Yes | No | No | No |
| Voice | Yes | Yes | Only the sprint list | No |
| Applying a meeting proposal | Yes | Yes | No | No |
| Dragging on the plan | No | No | No | Yes |

`isSprintOrIssueQuery` also exists twice with different contents, in `SprintsPage` and `SprintReportPage`.

## Scope

- The module is the only one that names queries to refetch after a change. Queries that aren't on screen are only marked
  stale, so this adds no requests for views nobody looks at.
- The optimistic update, its rollback and its refetch become one step for an issue change. A drag on the plan uses it too,
  so lists and an open issue show the new dates at once.
- The "own change is pending" check that keeps a board from flickering works for every issue change, not only those that
  remember to set `refetchesIssueLists`.
- Logging, editing and deleting time refreshes the plan.
- Deleted issues (`dropIssues`) move in unchanged.

## Acceptance criteria

- [ ] With the realtime connection blocked, each change in the table refreshes lists, the issue, sprints and the plan.
- [ ] Logged time shows in the plan's hour budget without a reload.
- [ ] With realtime working, one change fetches no query more often than today.
- [ ] No component calls `invalidateQueries` for issues, sprints, the plan or time itself.

## Testing

- Unit tests with a bare `QueryClient`: a table of changes and the queries that become stale, plus optimistic update and
  rollback, which have no tests today.
- One Playwright run with the realtime connection blocked: move a card, then see it on the plan and the sprints page.
