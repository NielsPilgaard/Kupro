---
title: 'Task 082: One module turns heard speech into a proposed change'
description: >-
  Voice and the meeting agent resolve a heard action (which issue, which value, how sure) in two separate copies that
  now disagree. One shared module gives both the same answer, so a meeting can no longer change the wrong issue.
status: 'Todo'
phase: 2
depends_on: ['015', '036', '048', '057']
purpose: 'Implementation spec for task 082.'
---

# Task 082: One module turns heard speech into a proposed change

## TL;DR

- **Why**: `MeetingService.ProposeAsync` and `VoiceService.OperationAsync` do the same steps by hand and have drifted.
  Worst case: a meeting hears a key that doesn't exist, text search finds one other issue, and full auto changes it.
- **What**: one module takes a heard action and its scope, and answers with the resolved change or the reason there is
  none. Voice and meetings both use it.
- **Where**: `Features/Voice/VoiceService.cs` (`OperationAsync`, `IssueAsync`), `Features/Meetings/MeetingService.cs`
  (`ProposeAsync`, `ContextAsync`), `Features/Meetings/ProposalValues.cs`.
- **Not**: what may apply without a tap ([057](completed/057-rename-by-voice.md) D3 and D4 stay as they are), merging
  the two offline readers, `VoiceReader`, or prompt changes.

Found by reading the code in the architecture review on 2026-12-26. Write a failing test for each row below first.

## What differs today

| Heard | Voice | Meetings | After this task |
|---|---|---|---|
| A key that doesn't exist (KUP-99) | Not found | Text search; a single hit becomes the target with full confidence | Not found: no proposal, and never a search for a similar key |
| "Next sprint" for an issue in another project | The issue's own project's next sprint | The meeting's project's, which fails with `invalid_sprint` on apply | The issue's own project's |
| A new issue | Keeps its confidence | Capped at 0.5, so the panel always says "unsure" | Keeps its confidence; it still waits for approval |

## Scope

- **Input**: the heard action and a scope: the project, the issue on screen (voice only), the issue hints, and the
  acting member.
- **Output**: the target issue or the candidates, the canonical value, the value before, display texts and the
  confidence; or why there is nothing (not found, unchanged).
- **Inside**: key, "this one" or words to an issue; the project the value is looked up in; normalising the value;
  dropping a change that changes nothing; capping the confidence when the issue is ambiguous.
- **Stays in Voice**: holds (`VoiceHold`), the undo request, navigation, creating a sprint.
- **Stays in Meetings**: the duplicate window, full auto, review and undo.
- Matching words against the hinted titles (`VoiceReader.MatchTitles`) runs for voice only today. Keep it an option of
  the scope, off for meetings: the model already gets the titles there.
- The hint, people and sprint queries both features build for the model become one, with each feature's own limits.
- `ProposalValues` becomes internal to the module where nothing else needs it.

## Acceptance criteria

- [ ] In full auto, a meeting sentence with an unknown key changes no issue, also when one issue's text mentions that key.
- [ ] "Move OPS-3 to the next sprint" in a meeting about another project proposes OPS's next sprint, and it applies.
- [ ] A clearly heard new issue isn't marked unsure in the meeting panel, and still waits for approval.
- [ ] Voice behaves as before: the corpus gate and `VoiceTests` pass unchanged.
- [ ] Resolving the issue and normalising the value are called from one place.

## Testing

- The module against Postgres, without HTTP or a meeting: a table of heard actions with the expected target, value
  and confidence, covering the rows above, several candidates, "this one" and an unchanged title.
- Meetings: one full-auto test per row of the table. Tests that only repeated the shared steps over HTTP go.
