---
title: 'Task 015: Meeting agent — AI in the room'
description: >-
  Agent listens during standup, planning and other meetings, turns speech into proposed ticket actions, and applies them
  either after per-ticket approval (suggest mode, default) or immediately with undo (full auto, opt-in).
status: 'In progress'
phase: 2
depends_on: [004, 006, 010, 012]
purpose: 'Implementation spec for task 015.'
---

# Task 015: Meeting agent — AI in the room

## TL;DR

Listen to a meeting, propose ticket actions ("move KUP-12 to next sprint"), and apply them. Two modes: **suggest**
(default — every action waits for approval, grouped by ticket) and **full auto** (applies at once, undoable). Users
will not trust this at first: suggest mode must prove itself before anyone turns on full auto.

See [product.md](../docs/product.md) (v1 scope), [ADR-001](../docs/adr/ADR-001-agent-parity.md),
[ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md).

## Prerequisite

- New ADR choosing the speech-to-text and LLM vendors; promote them from Candidate in the ADR-006 register.
  Verify Danish + English accuracy and whether Hviske supports realtime streaming.

## Scope

### Meeting session

- Start a session from the board or sprint view; pick a type (standup, planning, refinement, other) and a mode.
- Browser captures audio and streams it to the API; API streams it to the STT vendor and keeps the transcript.
- Clear "listening" indicator for everyone in the session; one click to pause or stop.
- Transcript ingest also works as plain text via API, so an external agent or meeting tool can feed it.

### Proposed actions

- LLM turns transcript segments into proposed actions using the same operations as the MCP tools (status, sprint,
  assignee, estimate, comment, create issue).
- Each proposal stores: target issue, operation, before/after diff, triggering transcript snippet, confidence.
- Vague references ("the login bug") are matched with search. If more than one issue matches, the proposal asks
  "which issue?" with the candidates and is never applied automatically.

### Modes

- **Suggest** (default): proposals appear live in a side panel, grouped by ticket. Per proposal: approve, edit, reject.
  Per ticket: approve all. Nothing changes until approved.
- **Full auto**: proposals are applied as they come and shown in a live feed with undo per action.
  Still held for approval in full auto: low-confidence proposals, ambiguous references, destructive operations
  (delete, close as won't-do), and creating issues.
- Workspace setting picks the default mode; only admins can enable full auto. Optionally restrict full auto to chosen
  operation types (e.g. status and sprint changes only).

### Building trust

- Suggest mode keeps an approval history: proposals made / approved unchanged / edited / rejected, per operation type.
- Show these stats next to the full-auto toggle ("you approved 47 of 50 status changes unchanged").
- End-of-meeting summary: what was applied, rejected, and left pending; pending proposals stay reviewable afterwards.

### Audit and undo

- Changes record the agent as actor, plus the meeting session and the approving user (suggest mode).
- Activity feed links each change to its transcript snippet.
- Undo per action and "undo whole meeting". Undoing a created issue deletes it, or cancels it if anyone has worked on it
  since ([ADR-008](../docs/adr/ADR-008-work-item-model.md)).

### Parity

- Sessions and proposals are API resources: list sessions, list proposals, approve / edit / reject a proposal.
- CLI: `kupro meeting proposals`, `kupro meeting approve|reject <id>`. MCP: `list_proposals`, `review_proposals`.
- Audio capture is browser-only — explicit opt-out for CLI/MCP; text transcript ingest has full parity.

### Privacy

- Session start notes that audio is being processed; audio is not stored after transcription.
- Transcript retention is a workspace setting (0 to 365 days). Default 0: transcripts and proposal snippets are deleted
  when the meeting ends, or after a day if nobody ends it.
- All processing stays with EU vendors from the ADR-006 register.

## Acceptance criteria

- [x] In suggest mode, saying "move KUP-12 to next sprint" in a meeting produces a proposal grouped under KUP-12 that
      shows the snippet and the diff, and changes nothing until approved.
- [x] Approve, edit and reject work per proposal; "approve all" works per ticket.
- [ ] In full auto, the same sentence moves KUP-12 within 5 s of speech, and undo reverts it.
- [x] In full auto, an ambiguous or low-confidence proposal waits for approval.
- [x] Only admins can enable full auto; the toggle shows approval stats from suggest-mode history.
- [x] Every agent change appears in the activity feed with actor, session and transcript snippet.
- [x] Proposals can be listed, approved and rejected via REST, CLI and MCP; parity test passes.
- [ ] Danish and English meetings both work.

Checked with typed transcript (API tests, `tests/e2e/tests/meeting.spec.ts`, keyword extractor). The 5 s speech
budget and Danish/English speech need the Scaleway key (ADR-015 IMP-001).

## Progress

- [x] Vendors: [ADR-015](../docs/adr/ADR-015-meeting-agent-vendors.md) (Scaleway, routed per language).
- [x] API: meetings, text transcript, proposals (issue matching, candidates, diff, snippet, confidence), suggest and
      full auto, review (approve, edit, reject), undo per proposal and per meeting, settings with suggest-mode stats,
      transcript retention job, activity feed link to meeting and snippet. Offline keyword extractor when no LLM is set.
- [x] CLI `meeting …` and MCP `meeting` + `review_proposals`; parity test passes.
- [x] Web: start from board or sprint view, listening indicator, browser audio (energy VAD → 16 kHz WAV per
      utterance), proposals panel, full-auto feed with undo, settings toggle with stats, end-of-meeting summary.
      Microphone shows only when a transcription model serves the meeting language.
- [x] In-person, online and mixed meetings: call audio from a shared tab or screen mixed into the microphone, and
      repeated proposals from several microphones dropped (ADR-015 IMP-005).
- [x] Production wiring: `scaleway-ai-key` and the model ids in the AppHost, deploy runbook row.
- [x] Extraction model spike with typed samples: `deepseek-v4.1-flash` at low reasoning effort replaces Mistral Small,
      plus extractor guards (ADR-015 IMP-006, IMP-007).
- [ ] Accuracy check with recorded standups (ADR-015 IMP-001); the key is set.
