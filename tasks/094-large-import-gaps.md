---
title: 'Task 094: Gaps the large production import found'
description: >-
  Imported files that no text mentions can't be found on their issue, and undoing a large import outlasts the web
  proxy, so the reply is lost and the CLI crashes. Also check uploads that take over a minute.
status: 'Todo'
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
2. **Undo loses its reply.** Undo deletes the rows, then the files one at a time, inside the request. With 2,000 files that
   took longer than the proxy's 60 s. The undo itself was complete, but the CLI crashed with a `NullReferenceException` on
   the proxy's answer, so it looked like a failure. `kupro issue delete` may share the cause: check it.
3. **Slow uploads, unchecked.** Traefik may cut an upload that takes over 60 s. The run's 60 MB took 10 s, so it didn't show.

## Scope

- **Files on an issue**: decide first how they show. Either a list of files on the issue (a new read on every surface, and a
  prototype for the web), or a list in the "Imported from" block, which is smaller but covers only imports. Issues already
  imported need it too.
- **Undo**: answer once the rows are gone, and delete the stored files in the background.
- **CLI**: an answer without a body, such as a proxy's 502 or 504, is an error message, never a crash.
- **Uploads**: send a file slowly enough to take 2 minutes. If it is cut, raise Traefik's `respondingTimeouts.readTimeout` in
  Dokploy and describe it in the [deploy runbook](../docs/runbooks/deploy.md).

## Acceptance criteria

- [ ] An imported file that no text mentions can be found and opened from its issue, in the web app, the CLI and MCP.
- [ ] Undoing an import with 2,000 files answers within 10 s, and its stored files are gone afterwards.
- [ ] The CLI reports a 504 without a body as an error.
- [ ] An upload that takes 2 minutes works on production.
