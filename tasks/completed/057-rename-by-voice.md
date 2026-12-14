---
title: 'Task 057: Rename an issue by voice, in a command and in a meeting'
description: >-
  One `title` operation in voice control and the meeting agent, from what was said to the diff, the undo and the
  activity log, so the site's "fixing titles by hand" promise holds. Built; a rename in a meeting always waits for
  approval, and by voice it follows the person's "apply without asking" switch.
status: 'Done'
phase: 2
depends_on: ['015', '036', '048']
purpose: 'Implementation spec for task 057.'
---

# Task 057: Rename an issue by voice, in a command and in a meeting

## TL;DR

- **Why**: the landing page promises "No more moving issues, fixing titles or assigning work by hand" in the meeting
  section, and the picked landing page (C3, [task 053](../053-site-story.md)) shows a rename by voice in its hero. Neither
  worked. The owner decided (2026-12-13) to build it rather than change the promise.
- **What**: a `title` value in `ProposalOperation`, read by voice control and by the meeting agent.
- **Where**: `Features/Meetings/` (`Meeting.cs`, `ProposalValues.cs`, `MeetingAgent.cs`, `MeetingService.cs`),
  `Features/Voice/` (`VoiceInterpreter.cs`, `VoiceReader.cs`, `VoiceService.cs`), the voice card and the meeting panel
  in `web/`, `kupro say` and the `kupro meeting` commands.
- **Not**: any other new operation ([task 056](../056-voice-parity.md)), or editing descriptions.

This is [task 048](../048-voice-understanding.md)'s D8, moved here and extended to meetings.

## Scope

### 1. The operation

- `ProposalOperation.Title`, added last. It is stored as text, so no migration is expected.
- `ProposalValues`: trim the new title and cap it at 500 characters like `CreateIssue`; `CurrentAsync` returns the
  present title; `Change` builds `UpdateIssueRequest(Title: …)`. A title equal to the present one proposes nothing.
- Undo restores the old title. The existing `changed_since_applied` check covers a rename someone else made meanwhile.
- Issue update already takes a title in the API, CLI and MCP, so parity needs nothing new there. The enum is in the API
  contract: regenerate the web and CLI clients.

### 2. Voice control

- Offline reader: "omdøb X til Y", "ændr/ændre titlen på X til Y", "kald X for Y", "rename X to Y", "change the title
  of X to Y", "call X Y". The issue is found by key, by "den her/this one", or by its old title.
- Everything after "til/to" is the new title, kept word for word. It must not be split at "og/and", and state or sprint
  words inside it are not commands: "omdøb KUP-3 til Flyt fakturaer til arkiv" is one rename.
- Model path: `title` in the JSON schema, the prompt's list of operations and one example per language.

### 3. Meeting agent

- Model path: `title` in the extractor's schema and prompt. Propose it only when someone says what the new title should
  be. "That title is misleading" is not a rename.
- Keyword extractor: only the strict form, a key and an explicit verb ("omdøb KUP-12 til …", "rename KUP-12 to …").
- Two proposals for the same issue with almost the same title count as one (`SameAction`, like new issue titles).

### 4. Web and CLI

- The voice card and the meeting panel show old title → new title, and the new title can be edited before approval, like
  other text values. EN and DA strings ([ADR-011](../../docs/adr/ADR-011-i18n.md)).
- `kupro say` applies it; the meeting commands print it.

## Decisions

- **D1 (owner, 2026-12-08)**: renaming is a voice operation (048 D8).
- **D2 (owner, 2026-12-13)**: build it next, and keep "fixing titles" / "rette titler" on the site.
- **D3 (owner, 2026-12-13)**: in a meeting a rename always waits for approval, like a new issue, so it can't be chosen for full
  auto. The title is free text from a transcript, and one misheard word would end up on the board.
- **D4 (owner, 2026-12-13)**: in voice control it follows the person's "apply without asking" switch, since it can be undone in
  one click. An uncertain match still waits for a tap.
- **D5 (built)**: "KUP-3 skal hedde Y" and "KUP-3 should be called Y" rename too, but only when the subject is an issue
  here: "barnet skal hedde Ida" is chat. "Call it a day" is never a rename.
- **D6 (built)**: when the old and the new title both hold "til/to", the split whose first half is a whole title wins
  ("omdøb Eksport af issues til CSV til Eksport til Excel").
- **D7 (built)**: words after a quoted new title ('til "Søgning" og luk den') are not part of it. The offline reader
  doesn't read them and reports itself unsure, so the model is asked.
- **D8 (owner, 2026-12-14)**: meeting renames ship dark. The release before this one has no `Title` in
  `ProposalOperation` and fails to list a meeting's proposals once one is stored, which a rollback must not do
  ([ADR-023](../../docs/adr/ADR-023-safe-delivery.md) §3). So `MeetingAgent:TitleProposals` is off in production (the
  E2E stack turns it on), and the first release after this one is in production makes `true` the default. Voice
  renames store nothing and ship now. Done 2026-12-14, once 057 was in production: `true` is the default and the E2E
  override is gone.

## Testing

- Corpus: untag the `title-op` cases in `pending.jsonl`, and grow them to at least 30 per language, with negatives
  ("titlen på KUP-3 er dårlig", "don't rename KUP-3") and titles that contain command words. The 048 gates stay.
- `VoiceReaderTests` per phrasing; `ProposalExtractorTests` for the strict rule and what it must ignore.
- `VoiceTests` and `MeetingTests`: propose, edit, approve, undo, undo after someone else's rename, a guest who may not,
  and full-auto settings that refuse `title`.
- One model run of `scripts/voice-eval.ps1`, since the prompt changes.

## Result

Offline, all 70 title cases pass (34 Danish, 36 English) and no negative changes anything. Model run 2026-12-13
(`deepseek-v4.1-flash`, reasoning off): every title case passes with `OfflineFirst`; with `Model` one fails, where it
kept a trailing ", please" (since then taken off in code; the models were not run again). Voice undo, as for every other field, does not check whether someone changed the issue since;
the meeting's undo does.

## Done when

- [x] "Omdøb KUP-12 til …" and "Rename KUP-12 to …" work in voice control and in a meeting, with undo
- [x] 048's D8 is marked built, and 056's table of what voice can do is updated
