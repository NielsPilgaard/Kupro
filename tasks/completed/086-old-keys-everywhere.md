---
title: 'Task 086: An imported issue answers to its old key everywhere'
description: >-
  An imported issue answers to its old key in every operation that takes an issue key, on REST, CLI and MCP. One module,
  IssueKeys, looks all of them up.
status: 'Done'
phase: 1
depends_on: ['004', '023', '060']
purpose: 'Implementation spec for task 086.'
---

# Task 086: An imported issue answers to its old key everywhere

## TL;DR

- **Why**: after a switch, people and agents keep using the old keys from commits, documents and chats. An agent that can
  read `PROJ-1` but gets `issue_not_found` when it updates it is stuck, and Kupro's MCP instructions tell it that the old
  key works.
- **What**: every operation that takes an issue key goes through `IssueKeys`.
- **Where**: `Features/Issues/IssueKeys.cs`, `IssueService.cs` (`NormalizeKey`), `Features/Comments/CommentService.cs`,
  `Features/Attachments/AttachmentService.cs`, `Features/Meetings/MeetingService.cs`.
- **Not**: new kinds of aliases, or old keys inside Markdown text.

## Scope

| Worked with an old key before | Only took the Kupro key before |
|---|---|
| Get, activity, log time, delete | Update, move (also before and after), relations, parent, comment, attach, choosing the issue of a meeting proposal, the sprint close review |

- `IssueKeys` answers with the issue, or with the not-found error, which names a deletion if there was one. A real key
  still wins over an alias, and a deleted key never leads to another issue
  ([060](060-delete-issue.md)).
- Bulk operations resolve all their keys in one query ([ADR-010](../../docs/adr/ADR-010-performance-budget.md)). An
  issue's old and new key in the same call mean the same issue.
- Events and responses carry the Kupro key, so open views update.
- **`#` in a batch**: `parent: "#0"` keeps pointing at an item in the same `create_issues` call. A parent by a bare
  `#4567` alias isn't supported there; the error says to use the Kupro key.
- [ADR-019](../../docs/adr/ADR-019-import.md) Keys lists where aliases work. Change it to "every operation that takes an
  issue key".

## Acceptance criteria

- [x] For an imported issue, every operation in the table works with the old key, in any case, on REST, CLI and MCP.
- [x] A deleted key never resolves, and the error names the deletion.
- [x] `create_issues` with `parent: "#0"` works as before.
- [x] No service normalises an issue key by itself.

## Testing

- One theory over all operations: Kupro key, old key, lower case, unknown, deleted.
- Query counts for a bulk update by old keys.

## Built

- **One lookup**: `IssueKeys.FindAsync` (many keys), `FindOneAsync` (the issue, or the error) and `MissingAsync` (the
  error, naming a deletion). Real keys take one query; old keys take two more, however many there are.
- **Also covered**, beyond the table: the `parent` filter of the issue list, "this one" and said keys in voice, and
  the Owners' copy of a feedback report.
- **Open views**: an issue panel opened on an old key switches its address to the Kupro key once the issue has loaded, so
  changes announced under that key reach it.
- **Tests**: `OldKeyTests` runs every REST operation with the Kupro key, old key, other case, unknown and deleted key, and
  counts the queries of a bulk update. The CLI, MCP, meeting, sprint close and realtime tests each have an old-key case.

Choices the spec left open:

- Request fields for an issue key allow 512 characters instead of 24, since a source URL can be an old key.
- An old key matches as the source wrote it, in all upper case or in all lower case. `Acme/Web#89` typed as `acme/Web#89` isn't
  found; that would need another index.
- `owner/repo#89` and URLs also work in a path when their slashes are encoded, which the CLI does.
- An unknown or deleted parent is still `invalid_parent`, now with the key or the deletion in its text.
- Once an imported issue is deleted, its old key is unknown: the trace of a deletion keeps only the Kupro key.
