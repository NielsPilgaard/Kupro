---
title: 'Task 094: Gaps the large production import found'
description: >-
  Imported files that no text mentions can't be found on their issue. Undoing a large import outlasted the web proxy, and
  the retry got an empty answer (fixed). Also check uploads that take over a minute.
status: 'In progress'
phase: 1
depends_on: ['023']
purpose: 'Implementation spec for task 094.'
---

# Task 094: Gaps the large production import found

## TL;DR

Task 023's production run on 2027-01-01 (10,500 issues, 2,000 files) passed, and showed three things to fix or check. The
first one matters most: to a customer it looks as if their files were lost.

## Findings

1. **Files nobody can see.** An import stores every attachment and ties it to its issue, but only files mentioned in a
   description or comment appear (as `attachment:ID`). Nothing in the API, CLI, MCP or web lists an issue's files. Most
   trackers keep files beside the text, so most imported files may be affected.
2. **Undo loses its reply (fixed 2027-01-02).** Undo deleted the stored files one at a time, inside the request. With 2,000
   files that took longer than the proxy's 60 s. The undo itself was complete, but the CLI crashed, so it looked like a failure.
   The crash had its own cause, in every write with an `Idempotency-Key`: when the caller hung up, the server stored an empty
   200 for the key, and the CLI's automatic retry got that. A request that threw also left its key "still running" for 24
   hours. Now a request with a key runs to its end, so a retry gets the real answer, or "still running" (409) until there is
   one, and a failed one frees its key.
   Stored files are deleted 16 at a time, for `kupro issue delete` too.
3. **Slow uploads, unchecked.** Traefik may cut an upload that takes over 60 s. The run's 60 MB took 10 s, so it didn't show.

## Scope

- **Files on an issue**: decide first how they show. Either a list of files on the issue (a new read on every surface, and a
  prototype for the web), or a list in the "Imported from" block, which is smaller but covers only imports. Issues already
  imported need it too.
- **Uploads**: send a file slowly enough to take 2 minutes. If it is cut, raise Traefik's `respondingTimeouts.readTimeout` in
  Dokploy and describe it in the [deploy runbook](../docs/runbooks/deploy.md).

## Acceptance criteria

- [ ] An imported file that no text mentions can be found and opened from its issue, in the web app, the CLI and MCP.
- [x] Undoing an import with 2,000 files answers well within the proxy's 60 s, and its stored files are gone afterwards: 5 s
      on the E2E stack (16 s before), bucket empty. Not timed on production.
- [x] A retry after a lost answer gets that answer, and a request that failed can be retried at once (`IdempotencyTests`).
- [ ] An upload that takes 2 minutes works on production.
- [ ] The "Kupro imports filling object storage" alert stayed quiet on 2027-01-01, the day of the production run (from
      [task 023](completed/023-import-framework.md)). Grafana couldn't be reached then.
