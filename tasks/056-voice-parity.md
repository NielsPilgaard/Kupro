---
title: 'Task 056: Voice parity — say anything you can click'
description: >-
  Voice can change seven things today: state, sprint, assignee, estimate, title, comment, and a new issue with only a title.
  This task brings it close to what the web app, CLI and MCP can do: the other issue fields, a new issue with details,
  logging time, relations, sprints and the plan. Each operation gets voice or a written reason why not, checked in CI
  like the CLI and MCP. Draft: grill the open questions before building.
status: 'Todo'
phase: 2
depends_on: ['036', '048', '057']
purpose: 'Implementation spec for task 056.'
---

# Task 056: Voice parity — say anything you can click

## TL;DR

- **Why**: the site's promise is "Nobody updates the tracker. It's up to date anyway." Voice is the core product
  ([task 048](048-voice-understanding.md) D1), yet it reaches far less than the CLI and MCP. The owner saw it in the
  Features page prototype (2026-12-13).
- **What**: more operations for `voice/interpret`, in tiers by how often people need them, and a parity check so that
  a new API operation must have voice or a reason.
- **Where**: `Features/Voice/` (schema, reader, service), `Meetings/ProposalValues.cs`, `Common/AgentSurface.cs`,
  `ParityTests`, `web/src/features/voice/` (the card), `kupro say`, the corpus in `tests/Kupro.Tests/Voice/corpus/`.
- **Not**: understanding the same commands better (048), answering questions (054), or the meeting agent (see D3).

## What voice can do today

Checked against `VoiceDtos.cs`, `Meeting.cs` (`ProposalOperation`) and `VoiceService.cs` on 2026-12-13.

| Area | By voice today | Missing |
|---|---|---|
| Issue fields | State, sprint (one that exists), assignee, estimate, title | Type, priority, labels, parent, start and due date, description |
| New issue | Title and project; always lands in Todo | Type, parent, assignee, estimate, priority, labels, dates, sprint |
| Comments | Add | Edit and delete (leave out, see tier 4) |
| Time | — | Log time, change or delete an entry |
| Relations | — | Add and remove |
| Sprints | Open one | Create (048 D9, built), rename and move dates, start, close |
| Plan | Open it | Milestones, capacity, an epic's dates |
| Meetings | — | Start, pause, end |
| Open a page | Issue, my issues, list, board, sprints, plan, new issue, settings, AI settings, imports, new import, members, new project, time, team time (048 D7) | The personal settings pages (profile, agents, voice, exports) |
| Filter | Project, person, sprint | State, label, type, priority |
| Any text field | Dictation | — |

## Scope

### 1. The parity check, first

Do this before adding operations, so the list of gaps lives in code and not in this file.

- Add `Voice` to `AgentSurface`. An operation that voice covers is declared next to the interpreter, the way
  `[CoversOperations]` does it for MCP; anything else carries `[NoAgentSurface(AgentSurface.Voice, reason)]`.
- `ParityTests` fails for an operation with neither. Reads count as covered when voice can open the page that shows them.
- Operations in tiers 1 to 3 start with the reason "Planned: task 056", so the test passes from day one and the
  remaining work can be found with a search.
- The operation list alone isn't enough: `updateIssue` counts as covered while most of its fields are not. A second test
  compares the fields of `UpdateIssueRequest` and `CreateIssueRequest` with the ones voice can set.
- Amend [ADR-001](../docs/adr/ADR-001-agent-parity.md): voice is a surface with parity by default and written opt-outs.

### 2. Tier 1: everyday changes

- **Issue fields**: priority, labels (add and remove), due and start date, type, parent, and adding to the description.
  "KUP-12 haster", "sæt label salg på den her", "deadline on Friday", "put it under Checkout".
- **A new issue in one sentence**: "Ny opgave til Mette i næste sprint: ret moms på fakturaen, tre timer." It still
  always waits for a tap.
- **Time**: "log to timer på KUP-12", "I spent half an hour on this yesterday". Only when the workspace has time
  registration on ([ADR-021](../docs/adr/ADR-021-time-registration.md)); otherwise the card says so.

### 3. Tier 2: connecting things

- **Relations**: "KUP-12 blokerer KUP-14", "remove the link between them".
- **Filters**: state, label, type and priority when opening a list or board. "Vis alle åbne bugs med label kunde."

### 4. Tier 3: sprints, plan and meetings

- **Sprints**: start, rename and move the dates. "Close the sprint" opens the close review and closes nothing: what
  happens to unfinished work is decided there.
- **Plan**: add and move a milestone, set a project's capacity from a month, move an epic's dates.
- **Meetings**: start, pause and end the meeting agent. Check first how this works while the agent holds the microphone.

### 5. Tier 4: opt out, with the reason in code

| Operation | Why voice leaves it out |
|---|---|
| Delete anything (comments, milestones, time entries) | A misheard word must not destroy something. Voice opens the page instead |
| Members, invites and roles | Changes who sees the data |
| Tokens, AI keys and routes, billing | Secrets and money |
| Running, undoing or finishing an import | Several steps with a mapping to check. Voice opens the import |
| Operator pages | Kupro staff only |

### 6. For every operation added

- A value reader in both the offline reader and the model schema, with the same result from both.
- At least 30 corpus cases per language, negatives included (048 §1), before the code.
- The diff on the voice card, an undo, and "via voice" in the activity log.
- `kupro say` applies it too. MCP stays opted out: agents call the tools directly.
- Features page copy that says voice can do it changes only once it is built ([task 053](completed/053-site-story.md)).

## Decisions

- **D1 (owner, 2026-12-13)**: voice parity should be higher.
- **D2 (proposed)**: voice never deletes and never changes access, secrets or money.
- **D3 (proposed)**: the new operations are for voice only at first. Renaming
  ([task 057](completed/057-rename-by-voice.md)) is the one exception. The meeting agent shares `ProposalOperation`, but its
  transcripts are long and nobody is addressing Kupro, so each operation is switched on there separately, after its
  own eval (048 D3).
- **D4 (proposed)**: voice operations get their own enum in `Features/Voice/`, so a voice-only operation can't turn up
  as a meeting proposal by accident.

## Open questions (to grill)

- Which changes may apply without a tap when "apply without asking" is on? Proposed: single fields that can be undone.
  New issues, relations, sprints and the plan always wait.
- Dates: does "fredag" on a Friday mean today or next week? Does "deadline" set the due date of the issue or of its epic?
- May one sentence change several issues ("flyt alle mine til næste sprint")? Proposed: up to ten, listed on the card,
  always with a tap.
- A label that doesn't exist: create it, suggest the closest one, or ask? Proposed: suggest the closest, create with a tap.
- How many operations fit in the model's schema before accuracy or the 3 s timeout suffers? Measure with
  `scripts/voice-eval.ps1` after tier 1.

## Testing

- `ParityTests` for operations and for issue fields.
- The 048 gates stay: no pinned corpus case regresses, and no negative case changes anything.
- `VoiceTests` per operation: interpret, apply, undo, a guest who may not, time registration switched off.
- `VoiceCard.test.tsx` for each new diff, and one Playwright flow: a new issue with details, spoken in Danish.
