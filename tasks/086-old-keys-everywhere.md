---
title: 'Task 086: An imported issue answers to its old key everywhere'
description: >-
  An imported issue can be read, deleted and have time logged by its old key, but not updated, moved, commented on or
  linked. Every route and tool that takes an issue key resolves it the same way.
status: 'Todo'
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

| Works with an old key today | Only takes the Kupro key today |
|---|---|
| Get, activity, log time, delete | Update, move (also before and after), relations, parent, comment, attach, choosing the issue of a meeting proposal, the sprint close review |

- `IssueKeys` answers with the issue, or with the not-found error, which names a deletion if there was one. A real key
  still wins over an alias, and a deleted key never leads to another issue
  ([060](completed/060-delete-issue.md)).
- Bulk operations resolve all their keys in one query ([ADR-010](../docs/adr/ADR-010-performance-budget.md)). An
  issue's old and new key in the same call mean the same issue.
- Events and responses carry the Kupro key, so open views update.
- **`#` in a batch**: `parent: "#0"` keeps pointing at an item in the same `create_issues` call. A parent by a bare
  `#4567` alias isn't supported there; the error says to use the Kupro key.
- [ADR-019](../docs/adr/ADR-019-import.md) Keys lists where aliases work. Change it to "every operation that takes an
  issue key".

## Acceptance criteria

- [ ] For an imported issue, every operation in the table works with the old key, in any case, on REST, CLI and MCP.
- [ ] A deleted key never resolves, and the error names the deletion.
- [ ] `create_issues` with `parent: "#0"` works as before.
- [ ] No service normalises an issue key by itself.

## Testing

- One theory over all operations: Kupro key, old key, lower case, unknown, deleted.
- Query counts for a bulk update by old keys.
