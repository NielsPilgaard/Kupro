---
title: 'Task 088: One way to grant AI hours'
description: >-
  The automatic first grant and the operator's grant go through one operation, `HoursGrants`, which tells open panels that
  the microphone is back and keeps a warning written at the same moment.
status: 'Done'
phase: 1
depends_on: ['043']
purpose: 'Implementation spec for task 088.'
---

# Task 088: One way to grant AI hours

## TL;DR

- **Why**: a workspace that gets its first extra hours automatically still sees the microphone off in every other open tab,
  until something else refreshes it. Beta users run into this at the moment they ask for help.
- **What**: both grants go through one operation, which always does every step.
- **Where**: `Features/Beta/HoursRequests.cs` (asking), `Features/Operators/OperatorHours.cs` (deciding).
- **Not**: how many hours are given, who may ask, or the emails' text.

## Scope

- The operation owns, in this order: the workspace lock, the lock on the month's usage row, keeping the times of the
  80 % and 100 % warnings, the grant, the queued emails, clearing the warnings, the commit, the realtime push and
  sending the emails.
- The automatic grant gains the usage row lock and the push.
- The push still goes before the emails, which can wait on a slow mail server.
- Declining a request keeps its own path, with the same lock and push as today.

## Acceptance criteria

- [x] After an automatic grant, a second open tab shows the microphone on without a reload.
- [x] A warning written while a grant is being made is either kept on the request or written after it, never lost.
- [x] The operator's grant behaves as before.

## Testing

- `HoursRequestTests`: the realtime event after an automatic grant, and a warning written during one. The existing tests
  stay as they are.

## Built

- **`Features/Beta/HoursGrants.cs`**: `RunAsync` takes the lock, lets the caller decide, and does every step of the grant
  the caller returns. Asking always goes through it, because only under the lock is it clear whether the request is the
  first. The operator's grant goes through it too.
- **Declining** has its own transaction in `OperatorHours.cs`, with the same lock and push.
- **Tests**: the realtime event after an automatic grant, and a 100 % warning written during one. Both failed on the old
  code. That the web refetches usage and the microphone state on this event was already in `web/src/api/changes.ts`.

## Not covered

- A warning that waits for a grant to commit is written after it, but its email counts against the total from before the
  grant. The operator's grant had this already.
