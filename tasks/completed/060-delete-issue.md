---
title: 'Task 060: Delete an issue'
description: >-
  Permanently delete an issue and its sub-issues, for typos, duplicates and test issues. Refused when time is logged
  on it or it was part of a closed sprint; Canceled stays the normal way to drop work. Members delete what they
  created, Owners anything. On REST, CLI, MCP and the web, with a confirmation that names what goes.
status: 'Done'
phase: 1
depends_on: ['004', '010', '034']
purpose: 'Implementation spec for task 060.'
---

# Task 060: Delete an issue

## TL;DR

- **Why**: an issue can't be deleted today, only Canceled, so typos, duplicates and test issues stay in lists and
  search for good. The only delete is undoing a whole import.
- **What**: a permanent delete of an issue and its sub-issues, after a confirmation that says what goes. Refused, with
  the reason, when it would erase time records or a closed sprint's report.
- **Where**: `Features/Issues/` (rule, service, endpoints), `IssueCommands.cs`, `KuproTools.cs`,
  `web/src/features/issues/IssuePanel.tsx`, the import's re-run (§3) and meeting undo (§4).
- **Not**: a trash or restore, bulk delete from the list or board, deleting by voice
  ([task 056](../056-voice-parity.md) D2), deleting projects or sprints, changing what Canceled does.

## Decisions (owner, 2026-12-14)

- **D1: Permanent, no trash.** A trash needs a filter on every query, a restore flow and a retention job. Canceled
  already covers "we may want this back".
- **D2: Sub-issues go with it.** Deleting an epic deletes its features and tasks, all or nothing. The caller has to ask
  for that explicitly (§1), and the confirmation counts them. To keep a sub-issue, move it out first.
- **D3: Time blocks it.** An issue with time entries can't be deleted
  ([ADR-021](../../docs/adr/ADR-021-time-registration.md)). The same goes for an issue whose entries were all deleted:
  their history is a record too, and the database already refuses it.
- **D4: A closed sprint blocks it.** A closed sprint's report and burndown are sums over the sprint ledger, and the
  ledger rows go with the issue. Deleting one would change a finished sprint's numbers. In an active sprint the rows
  go too, as if the issue had never been in it.
- **D5: Members delete what they created, Owners anything.** "Created" includes issues made by an agent acting for that
  member, and issues the meeting agent created from a proposal that member approved; an agent deletes only issues it
  created itself. The rule holds for every sub-issue. Guests can't delete.
- **D6: A trace stays.** Workspace, key, who, when and from which surface; never the title or text, which may be the
  reason for the delete. Opening `KUP-12` afterwards says it was deleted, and by whom.
- **D7: MCP gets its own tool, `delete_issue`.** Not an option in `update_issues`: whoever has pre-approved that tool
  would have pre-approved deletes too. The tool count has no limit since 2026-12-18
  ([ADR-001](../../docs/adr/ADR-001-agent-parity.md) IMP-003), so no other tool has to merge to make room; `tools/list`
  stays under its byte limit.

- **D8: No setting for who may delete.** D5 already limits Members to their own issues.
- **D9: Undoing a meeting's "create issue" deletes the issue** instead of canceling it, as long as nobody has worked on
  it since (§4). Otherwise it is canceled, as today.

## Scope

### 1. API

- `GET …/issues/{key}/deletion` returns what a delete would take and what stops it: counts of sub-issues, comments and
  files, and `blockers` (`{ kind: time | closedSprint | notCreator, issueKey }`, at most 50, plus the total). The web
  dialog, the CLI and the MCP tool read it.
- `DELETE …/issues/{key}?withSubIssues=true` returns `204`. `[WorkspaceRole(Member)]`; D5 is checked in the service.

| Answer | When |
|---|---|
| `404 issue_not_found` | No such issue. The detail names the deletion if there was one (D6) |
| `403 not_issue_creator` | A Member, and someone else created the issue or one of its sub-issues |
| `409 issue_has_sub_issues` | It has sub-issues and `withSubIssues` isn't set |
| `409 issue_has_time` | Time entries or time history on any of them |
| `409 issue_in_closed_sprint` | Any of them is in, or has ledger rows in, a closed sprint |
| `409 issue_conflict` | A sub-issue was added while deleting |

- The issue is addressed by its key or an import alias, like every other issue route.
- Keys are never reused: `Project.IssueCounter` only goes up.

### 2. Service (`IssueService.DeleteAsync`)

- One transaction: lock the sprints first (`SprintLedger.LockSprintsAsync`, which must come before any other lock),
  then the issue and its sub-issues `FOR UPDATE`; check the blockers; delete.
- Time logged between the check and the delete hits the restricting foreign key. Map that to `issue_has_time`, not a 500.
- `parent_id` restricts too: clear it inside the set before deleting, as import undo does (`DeleteCreatedAsync`).
- Goes by cascade: comments, activity, relations, labels on it, sprint ledger rows, meeting proposals for it, import
  aliases and conflicts.
- **Attachments don't cascade** (`SetNull`): delete their rows in the transaction and the stored files after the
  commit. A file that fails to delete is logged and doesn't fail the request. A link to one of these files pasted into
  another issue stops working.
- **Feedback reports** ([task 047](../047-feedback-widget.md) D6): this delete is the only way a report's personal data
  goes, so it takes the `FeedbackReport` (raw description, reporter) and the `OwnerOnly` raw screenshot too. Other
  reports can follow this issue for their status emails, with a restricting foreign key: point them back at their own
  issue first. The reporter's `FeedbackContact` stays, or the next report would reset the three-confirmations limit and
  an old stop link would find no one to stop: with their last report in the workspace it keeps only a hash of the
  address, the confirmation count and time, and the stop. Lookups by address then match the hash too.
- The trace (D6) is written in the same transaction: a tenant-owned `issue_deletions` table, one row per deleted issue.
- Realtime: a new `issuesDeleted` event with the keys, the actor and the surface. Today's `changed` event makes clients
  refetch the issue, which would now be a 404. It invalidates the plan cache like the other issue events.

### 3. Imports

Undo is so far the only thing that deletes an imported issue. Re-runs don't expect one to be missing: `LoadKnownAsync`
leaves it out of the known items, while the batch write still finds its `imported_items` row and uses the old ID. Start
with a failing test, then:

- A re-run **doesn't bring back** an issue deleted in Kupro. It skips the item, its comments, files, relations and time,
  and the report counts it as "deleted in Kupro".
- Source items under a deleted parent come in without a parent, and the report lists them.
- Undo still works after some of the import's issues have been deleted.

### 4. Meetings

`MeetingService.RevertAsync` sets the issue to Canceled today, for one proposal and for "undo whole meeting".

- It deletes the issue when all of its activity comes from that meeting, and it has no comments, files, sub-issues,
  relations or time from anyone else, and nothing in §1 blocks it. Otherwise it cancels the issue, and the meeting says
  so: "KUP-12 was changed since, so it was canceled instead of deleted".
- The undo acts as the meeting agent, which created the issue, so D5 holds whoever presses Undo.
- **The proposal has to survive.** `MeetingProposal.IssueId` cascades, so deleting the issue would take the proposal, and
  its Undone status, with it. Clear `IssueId` on this meeting's proposals for the issue and save their status in the
  same transaction as the delete. The meeting still lists them, without a link to the issue.
- No extra confirmation: the issue is minutes old and untouched.

### 5. CLI

`kupro issue delete <key> [--with-sub-issues] [--dry-run] [--yes]`. In a terminal it shows what goes and asks; without
one it needs `--yes`. A refusal prints the blocking keys and suggests `kupro issue close <key> --canceled`.

### 6. MCP

- `delete_issue` (`Destructive = true`): `key`, `withSubIssues`, `dryRun`. One issue per call. `dryRun` returns the
  counts and blockers from §1; the description tells the agent to run it first and to prefer `state=canceled` for work
  that was real. It covers `deleteIssue` and `getIssueDeletion`.
- `tools/list` stays under its byte limit (ADR-001 IMP-003) with the new tool; if it doesn't, shorten descriptions
  before raising the limit.
- Update the `kupro` skill (`src/Kupro.Cli/Skill/kupro/SKILL.md`): when to delete or cancel.

### 7. Web

A small change to an existing screen, so no prototypes (AGENTS.md rule 11).

- The issue panel's header gets a "More" menu (`…`) with **Delete issue…**. On the phone too.
- The dialog follows the [design guide](../../docs/design-guide.md) (destructive fill only inside the dialog) and
  [branding](../../docs/branding.md): "Delete KUP-12 and its 3 tasks? This can't be undone.", then the comments and files
  that go. The focus starts on Cancel.
- When blocked, the dialog says why, lists the issues, and offers **Mark as Canceled** instead of Delete.
- Afterwards the panel closes and a toast says "KUP-12 deleted". There is no Undo in it.
- Someone else with the issue open gets "KUP-12 was deleted by Anna", and the panel closes. Lists, the board, sprints
  and the plan drop it without a reload.
- EN and DA.

### 8. Docs

- [ADR-001](../../docs/adr/ADR-001-agent-parity.md) IMP-003: `delete_issue` in.
- [ADR-008](../../docs/adr/ADR-008-work-item-model.md): record the decisions (what a delete takes, what blocks it, who may,
  no trash) and that activity goes with the issue.
- [ADR-020](../../docs/adr/ADR-020-sprint-close-burndown.md): ledger rows are "never updated or deleted", except with their
  issue, and never in a closed sprint.
- [ADR-021](../../docs/adr/ADR-021-time-registration.md): "Deleting an issue is not possible" becomes a link to ADR-008.
- [ADR-019](../../docs/adr/ADR-019-import.md): what a re-run does with an issue deleted in Kupro.
- [Task 015](../015-meeting-agent.md), "Audit and undo": undoing a created issue deletes it, or cancels it if it was changed.
- [Task 039](039-safe-delivery.md): drop issue delete from "Not in the product".

## Acceptance criteria

- [x] A Member deletes an issue they created, on the web, in the CLI and over MCP; it is gone from lists, the
      board, search, the plan and sprints, and its files are gone from storage.
- [x] An issue with sub-issues is refused without `withSubIssues`; with it, all of them go or none do.
- [x] Time entries, time history or a closed sprint on any of them refuses the delete and names the issue.
- [x] A closed sprint's report and burndown are the same before and after every allowed delete.
- [x] A Member can't delete someone else's issue, nor a parent with someone else's sub-issue under it; an Owner can.
- [x] The next issue in the project gets a new number, also after the newest one is deleted.
- [x] Opening a deleted key says who deleted it and when, without the title.
- [x] An import re-run doesn't bring a deleted issue back and doesn't fail; Undo still works.
- [x] Undoing a meeting's created issue deletes it when untouched and cancels it when someone has worked on it; the
      meeting still shows the proposal as undone.
- [x] The parity test passes without an opt-out, and `tools/list` stays under its byte limit.

## Testing

- API (`IssueDeleteTests.cs`): each row of the table in §1; the cascade, table by table, a feedback report and its raw
  screenshot included, and its reporter's contact reduced to a hash that still counts confirmations and honours an old
  stop link; attachments removed from storage, and a storage failure that doesn't fail the request; time logged during a delete; an agent token on its own
  and on others' issues; another workspace's key is a 404; the trace holds no title.
- Sprints: ledger totals for an active sprint after a delete; a closed sprint's review unchanged.
- Imports: a re-run with a deleted issue, with a deleted parent, and Undo after a delete.
- Meetings (`MeetingTests.cs`): undo of a created issue, untouched and after an edit, a comment, a sub-issue and logged
  time; undo of a whole meeting that created an issue and then changed it; the approving Member deletes it directly.
- MCP (`McpTests.cs`): `dryRun` deletes nothing; a delete, a refusal and an agent on someone else's issue; the byte limits.
- Web (`IssuePanel.test.tsx`): the dialog's counts, the blocked state, focus on Cancel, the remote-delete toast.
- E2E: `@flow:issue-delete` in `flows.ts`, desktop and the `mobile` project; the CLI delete in `cli-issues`.

## Result

Built 2026-12-25. The rules, with pasted images, meeting-made issues and what stays of a feedback reporter, are in
[ADR-008](../../docs/adr/ADR-008-work-item-model.md#deleting-an-issue). Beyond the spec:

- **What the caller was shown**: the check returns a `version` of the sub-issues it counted. Sent with the delete, it
  answers 409 `issue_conflict` when they are no longer the same. The web and the CLI always send it.
- **Import record**: the title and text the import last saw are cleared from it. The deleted issue's number stays taken,
  so a later run doesn't give it to another item, nor does a new project that reuses the key of one an import undo
  removed. The report names a deleted item by its source key only.
- **Meeting-made issues** (changes D5, decided by the owner 2026-12-25): `createdBy` names who started the meeting, also
  on issues made before; the activity still names the meeting agent and the approver. Undo works whoever presses it.
- **Old keys**: a deleted key answers "deleted by", also when an imported issue has the same key as its old one.
- **Meeting undo**: another meeting's proposal on the issue counts as work on it, so the issue is canceled. Undoing the
  created issue also marks what the same meeting changed on it as undone, and rejects what it still proposed for it.
- **Writing to an issue while it is being deleted** (a comment, file, relation or sub-issue) answers that the issue, or
  the parent, doesn't exist.
- **Feedback**: an open confirmation link is cleared with the last report. A reporter whose report followed the deleted
  issue hears where their own issue stands.
- **The unmasked screenshot** is counted only for Owners on the web, who are the only ones who can see it.
- **MCP list**: the 19 KB limit is gone ([ADR-001](../../docs/adr/ADR-001-agent-parity.md) IMP-003).
- **Export**: the trace of deleted issues is in the workspace export.
- **Web**: Guests don't see the More menu, since Delete is all it holds. A missing issue now shows at once instead of
  after three retries.

A file whose upload is still under way when its issue is deleted can arrive afterwards and stay in storage, where no
one can reach it: an upload link works for 10 minutes. Nothing sweeps storage for such files yet.

An issue deleted while an import run is copying onto it can fail that run; the next one goes through.
