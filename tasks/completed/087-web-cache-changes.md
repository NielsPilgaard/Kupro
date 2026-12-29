---
title: 'Task 087: One place decides what a change refreshes in the web app'
description: >-
  One module in the web app, `changes.ts`, knows which cached queries each kind of change affects, for the app's own
  changes and for realtime events.
status: 'Done'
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
- **Where**: `web/src/api/changes.ts`, used by `web/src/api/issues.ts`, `realtime.ts`, `time.ts`, `meetings.ts`, `voice.ts`,
  `web/src/features/plan/PlanPage.tsx`, `web/src/features/sprints/`.
- **Not**: another cache library, offline support, new realtime events.

## What refetched before, after an issue changed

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

- [x] With the realtime connection blocked, each change in the table refreshes lists, the issue, sprints and the plan.
- [x] Logged time shows in the plan's hour budget without a reload.
- [x] With realtime working, one change fetches no query more often than today.
- [x] No component calls `invalidateQueries` for issues, sprints, the plan or time itself.

## Testing

- Unit tests with a bare `QueryClient`: a table of changes and the queries that become stale, plus optimistic update and
  rollback, which have no tests today.
- One Playwright run with the realtime connection blocked: move a card, then see it on the plan and the sprints page.

## Built

- **`changes.ts`**: `Change` lists the kinds of change, and `affects` says which queries each makes old. Mutations use
  `useChange`, an issue change that shows at once uses `useIssueChange`, voice uses `applyChange` for its several
  requests, and realtime uses `reportEvent`.
- **One fetch per change**: while this tab has a change pending, the person's own realtime events wait, and the refetch
  when it settles covers both. Measured on the E2E stack, ten title edits each with the plan and the sprint board open:
  every query is fetched as often as before, and the open issue once instead of twice.
- **Overlapping moves**: a refetch also waits while another optimistic change is pending, so moving two cards quickly
  doesn't send the second one back for a moment.
- **Refused changes** refetch too: the rollback restores what this tab knew, which may be old.

## Choices made

- What is said in a meeting refreshes issues only when full auto applied something. Otherwise it only refreshes the
  meeting. Before, every utterance refetched the lists.
- Comments report to the module as well, as a change to the issue's activity.
- The plan's optimistic update covers dates only, as before. Hours and health come from the server.

## Not covered

- Writes from the import pages (undoing an import, taking the source's value in a conflict) refresh issue views only
  through realtime, as before.
- With an epic open, a change to one of its sub-issues doesn't refetch the epic, with or without realtime, as before.
- If the server's answer arrives before the realtime event for the same change, that change refetches twice. It didn't
  happen in the 20 measured changes.
