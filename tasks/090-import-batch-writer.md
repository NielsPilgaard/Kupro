---
title: 'Task 090: One batch writer for the import'
description: >-
  Each phase of an import handles batching, retries and "already written" by hand, and not all of them the same way.
  One internal writer makes every phase safe to retry. Waits until the import commit needs other work.
status: 'Todo: start when ImportCommit needs other work'
phase: 1
depends_on: ['023']
purpose: 'Implementation spec for task 090.'
---

# Task 090: One batch writer for the import

## TL;DR

- **Why**: if the database connection drops just as a batch commits, the batch is tried again. Issues check inside the
  transaction whether they were already written. Attachments, comments and worklogs check before it, so the run would
  fail. Change history has no check per batch, so entries could appear twice. This is rare and read from the code, not
  seen in a run.
- **What**: one internal writer that writes a batch of one kind once. Each phase gives it only the rows.
- **Where**: `Features/Imports/ImportCommit.cs` and its `.History`, `.ReRun` and `.Plan` parts.
- **Not**: what is imported, the order of the phases, or parallel writing.

## Scope

- First a test that makes a commit succeed and then report failure, once per phase. If no phase fails, close this task.
- The writer owns: collecting batches, skipping repeated and already written records inside the transaction, starting over
  cleanly on a retry, the counts, new people and the realtime event.
- A batch that turns out to be written already still adds its counts to the report.
- Change history needs a mark that a batch was replayed, saved with the batch.
- The steps the dry run and the run share before writing (known records, held minutes, reading the source) become one
  preparation step.
- Fix on the way: the web's progress assumes comments come before attachments, and the run does the opposite
  (`web/src/features/imports/wizard.ts`, `phaseOf`).

## Acceptance criteria

- [ ] A lost commit answer in any phase gives the same result as a run without one: no failure, no duplicates, right counts.
- [ ] A 10,000-item import takes no longer than before.

## Testing

- The commit-failure test above, for every phase. The existing `ImportCommitTests` stay unchanged.
