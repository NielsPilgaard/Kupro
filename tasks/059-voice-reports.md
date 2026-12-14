---
title: 'Task 059: Voice reports — send a failed push-to-talk recording to Kupro, with consent'
description: >-
  When push to talk goes wrong (not understood, wrong reading, undone, timed out), the person can send that one
  recording to Kupro with an explicit, per-recording yes. The browser keeps the last utterance in memory only so it
  can be sent; nothing is stored unless the person says so. Operators listen in the backoffice; a recording becomes a
  text corpus case (task 048) and its audio is deleted within 90 days. The person can see and delete what they sent.
status: 'Todo'
phase: 2
depends_on: ['036', '048', '040']
purpose: 'Implementation spec for task 059. Draft: grill before building.'
---

# Task 059: Voice reports — send a failed push-to-talk recording to Kupro, with consent

## TL;DR

- **Why**: voice is the core product (048 D1), and a command that does nothing costs more trust than any other bug.
  Today production can only count the gap (`kupro.voice.reads`), not hear it. Text alone can't tell a transcription
  miss ("importér projekt" heard as "Importerer projekt") from a reading miss, or show accents, noise and microphones.
  The person who just hit the miss is the best source of the case, if they want to give it.
- **What**: after a push-to-talk utterance goes wrong, the card offers "Send this recording to Kupro". The person
  can play it back, sees what is sent, who hears it and for how long, and taps Send. Nothing is pre-ticked and nothing
  is sent without that tap. The report lands in the operator backoffice; the person sees and deletes their reports in
  profile settings.
- **Where**: `web/src/features/voice` (offer, consent, playback), `Features/Voice/Reports/` (intake, storage,
  retention, the person's own list), `Features/Operators/` (review), OVHcloud Object Storage.
- **Not**: meeting audio, always-on capture or a blanket "always send", sending anything that worked, storing audio
  for every utterance, audio in the repo, using reports to train a vendor's model, speaker identification.
- **Answers**: the open question in [task 048](048-voice-understanding.md#open-questions) ("send a not-understood
  utterance to Kupro, opt-in"), for audio and text, one recording at a time.

## Decisions (proposed, for the owner)

- **D1 — One recording, one yes.** Consent is per recording, given by tapping Send after seeing what is sent. No
  standing "always send my failures" setting in v1: express permission each time is the promise, and it keeps the
  question honest. Revisit if people ask for it.
- **D2 — Nothing is stored before the yes.** The browser keeps only the last utterance, in memory, for as long as
  its offer can still be made (§1): while its card is open, and after an applied change until the Undo toast goes (at
  most 30 s). It is dropped when the offer ends, the next utterance starts or the page unloads, whichever is first. The voice endpoints still keep nothing
  ([ADR-015](../docs/adr/ADR-015-meeting-agent-vendors.md) IMP-004, task 036's "audio is never stored" test stays as
  it is). A report is a second, separate upload made only after consent.
- **D3 — Kupro is the controller for reports.** A report is the person's gift to Kupro to improve voice, not
  workspace data: legal basis consent (GDPR Art. 6(1)(a)), purpose limited to improving voice understanding and
  transcription. It is not used to identify speakers, so it is not biometric data in the Art. 9 sense; the privacy
  page says so. Needs the owner's legal review (manual step).
- **D4 — The workspace can say no.** A workspace Owner can switch the offer off for everyone in the workspace
  (`voiceReports: allowed | off`, default `allowed`). A company that forbids sending audio outside its tools gets that
  without asking each member. Off hides the offer; it doesn't delete reports already sent (each person still can).
- **D5 — Operators only, and every listen is logged.** Only the `kupro-operator` role can list, play or download
  reports, as an `OperatorAction`. Workspace Owners and members never see another person's report.
- **D6 — Audio is short-lived; text may last longer.** Audio is deleted by day 90 after it was sent (§3), or sooner
  when an operator closes the report. A closed report may become a corpus case (task 048) as text only, after a person has
  removed names and anything personal: the corpus line has no link back to the person. No audio enters the repo.
- **D7 — EU only.** Reports are stored in OVHcloud Object Storage and re-transcribed (if at all) on the EU route
  ([ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md), [ADR-022](../docs/adr/ADR-022-ai-providers-byok.md)), never
  through a workspace's own key: the workspace didn't send this, the person did. Not metered against the workspace's
  AI budget.
- **D8 — Prototype first** (AGENTS.md rule 11): `prototypes/voice-report/`, before any `web/` code.

## Scope

### 1. When the offer appears

The offer shows on the voice card (top bar style) and the bottom sheet (thumb style) when an utterance went wrong:

| Trigger | Reading or event |
|---|---|
| Not understood | `none` with `notUnderstood` or `notFound` |
| Nothing heard | a recording long enough to keep, but the transcript came back empty |
| Wrong reading | the person taps "That's not what I said" on an operations, navigation or dictation card (new, small link) |
| Undone | Undo within 30 s of applying a voice change: the toast gains "Tell us what went wrong", which opens the offer |
| Slow or failed | the card shows a reading after the 3 s model timeout fell back, or the call failed: the offer is on that card |

Not offered when: the workspace has reports off (D4), the recording is gone (D2: the offer ended, a new utterance
started, the page reloaded), the person is over the daily limit (§3), or the recorder kept nothing. A press shorter
than the minimum speech length gives `nothingHeard` with no recording (`recordUtterance().stop()` returns `null`), so
there is nothing to play or send; the recorder contract stays as it is.

Typed misses get a text-only offer: on the web, a miss typed in "Or type it" shows the same offer without Play and
without audio; in the CLI, `kupro say --report` (§4).

### 2. Consent and what is sent

One step, in place, no new page. The prototypes decide the form; every direction must have:

- **Play** the recording first, so the person hears exactly what is sent. Keyboard and screen-reader usable.
- **What is sent**, in plain words: the recording, what Kupro heard (transcript), what Kupro understood (both
  readings), the screen you were on, your language, browser and app version. A short optional note ("What did you
  mean?"), typed.
- **Who and how long**: "Kupro's team listens to it to make voice better. The recording is deleted within 90 days.
  You can delete it any time in your settings." With a link to the privacy page section.
- **Send** and **Don't send**, equal weight. Nothing pre-ticked, no dark pattern, nothing in the app depends on the
  answer (consent must be freely given). Don't send closes the offer and drops the audio.
- After Send: a toast "Sent. Thank you." with a link to the person's reports.

Payload (`POST api/v1/workspaces/{workspace}/voice/reports`, multipart):

- `audio`: the utterance as recorded (16 kHz WAV, ≤ 25 s, ≤ 1 MB); optional (text-only reports from typing).
- `report` (JSON): trigger (§1), transcript, `reader` and `why`, the offline and model readings as returned, the
  applied-then-undone operation if any, route pattern (never IDs or query values, as in task 047), UI and speech
  language, button style, browser and OS, app version, transcription and model route names (not keys), the latency
  per step, the optional note, and `consentTextVersion`.
- The server re-checks D4 and the limits, derives the person and workspace from the session (never from the body),
  and stores the audio under a server-made key.

### 3. API (`Features/Voice/Reports/`)

- `POST …/voice/reports` → `201` with the report id. `403 voice_reports_off` when the workspace has them off.
  `429` over the limit: 10 reports a person a day, in configuration. `audio` is absent for a typed miss.
- `GET api/v1/me/voice-reports` → the person's own reports (date, workspace, trigger, transcript, status, the day
  the audio goes), newest first, paginated. `GET …/me/voice-reports/{id}/audio` plays the person's own recording.
- `DELETE api/v1/me/voice-reports/{id}` → deletes the audio and the text now; keeps only the consent record (§5).
  This is also withdrawing consent.
- Workspace setting `voiceReports` (`allowed | off`) on the existing workspace settings endpoint, Owners only.
- Operator (`Features/Operators/`, `[Operator]`): `GET operator/voice-reports` (filters: trigger, language, status,
  date), `GET operator/voice-reports/{id}`, `GET …/{id}/audio`, `PATCH …/{id}` (status `new | triaged | corpus |
  closed`, a private note), `DELETE …/{id}`. Closing a report is where the reviewer removes names and anything
  personal from the text before it may become a corpus case (D6, task 048's corpus job). Every read of audio and every change is an `OperatorAction`.
  Cross-tenant reads stay in `OperatorService`.
- Storage: a `voice_reports` table with `WorkspaceId` and `UserId` ([ADR-009](../docs/adr/ADR-009-multi-tenancy.md)),
  the audio in Object Storage under `voice-reports/{workspaceId}/{reportId}.wav`, server-side encrypted. Not in the
  workspace export (task 016): it is the person's, not the workspace's; the person's own data request includes it.
- Retention job (daily): deletes audio that is 89 days old or older, so with one run a day every recording is gone by
  day 90 (the one-day margin is the job interval; a shorter interval may shrink it, never remove it). Audio of a
  closed report goes on the next run. The report text goes 12 months after it was sent (OQ-1), unless it became a
  corpus case (then the corpus line, without the person, is what stays). A missed run is an alert
  ([ADR-014](../docs/adr/ADR-014-observability.md)).
  Reports go with the person's account and with the workspace when either is deleted.
- Observability: `kupro.voice.reports{trigger, outcome}` counts sent, declined and offered (counts only, never words),
  so the Usage dashboard's "Voice understanding" row shows how often people help.

### 4. Web, CLI, MCP

- **Web**: the offer and consent in `VoiceCard` and the bottom sheet; the microphone module keeps the last utterance
  in memory and drops it on close, on the next utterance and on unload; profile settings → Voice gains "Recordings you
  sent" (list, play, delete, when each goes); workspace settings → AI gains the `voiceReports` switch; the operator
  backoffice gains a Voice reports table (play, transcript, readings side by side, status, note). EN and DA, brand
  voice ([branding](../docs/branding.md)), testids on every control.
- **CLI** ([ADR-001](../docs/adr/ADR-001-agent-parity.md)): `kupro say` gains `--report` after a miss (text only, same
  consent prompt in the terminal, `--yes` does **not** answer it: consent can't be scripted away). `kupro me
  voice-reports list|delete <id>`; `kupro workspace update --voice-reports allowed|off` (Owners); `kupro operator
  voice-reports list|show|audio|update|delete`.
- **MCP**: an explicit opt-out for sending reports (agents don't speak, and an agent can't give a person's consent).
  The workspace setting is in the existing workspace settings tool. Operator reads join the read-only `operator` tool.
- **Audio upload**: web-only, as in task 036 (CLI and MCP opt-outs for audio).

### 5. Consent record

Each report stores who consented, when, from which surface, and the consent text version (EN and DA texts kept in
the repo, versioned). When the report is deleted (by the person, an operator or retention), a consent record stays:
person, time, version, deleted time, never audio or text. It proves the yes and the deletion, and goes when the
account goes.

### 6. Docs

- Amend ADR-015 IMP-004 (and the voice line in ADR-022): audio is never stored, except a report the person chose to
  send (task 059), with D2 to D7 in short.
- Privacy page, EN and DA (`site/src/legal/*/Privacy.astro`, section "Talking to Kupro"): what a report holds, the
  purpose, consent as the basis, who listens, 90 days for audio and 12 months for text, delete any time, not used to
  identify anyone, EU storage. Retention table rows. The owner's legal review before it ships.
- Task 048: link this task from its open question and from "Closing the gap" step 2.
- Help: one paragraph on what "Send this recording" does.

## Prototypes

`prototypes/voice-report/`, self-contained, design-guide tokens, Device (desktop, 360 px phone), Language (EN, DA)
and Theme in the bar, built on the `prototypes/voice-control/` card and sheet.

| Question | Directions | Pick |
|---|---|---|
| The offer and consent on a miss | 01 an inline line under "not understood" that expands into the consent block in the card · 02 a second step in the card/sheet: play, what is sent, Send / Don't send · 03 a small dialog over the card, led by the playback | — |
| "That's not what I said" and the undo toast | in each of 01 to 03 | — |
| Recordings you sent (profile) and the workspace switch | 04 | — |
| Operator review: list, play, readings side by side, status | 05 | — |

## Open questions

- **OQ-1**: Retention: 90 days for audio and 12 months for text, or shorter? The corpus only needs the text once a
  person has reviewed it.
- **OQ-2**: Should a report also land as an issue in the operator's own Kupro workspace (as task 047 does for
  feedback), with the text and a backoffice link but no audio? Useful for triage by agents; it copies personal text
  into a second place. Proposed: no in v1, the backoffice is enough.
- **OQ-3**: Is a standing opt-in ever wanted ("send my misses without asking")? D1 says no for v1.
- **OQ-4**: Can the audio be used to measure transcription (048's audio mode) beyond the 90 days, with a second,
  separate yes? Proposed: no; the owner's recordings (048 manual step) cover that.
- **OQ-5**: Minimum age or workspace types where the offer is off by default (schools)? Kupro has none today.

## Acceptance criteria

- [ ] After "not understood", the card offers to send the recording; playing it plays exactly the utterance; Send
      stores one report with audio and text; Don't send stores nothing.
- [ ] Without a tap on Send, nothing about the utterance reaches storage: task 036's "audio is never stored" test
      still passes, plus a test that closing the card, a new utterance and a reload drop the audio in the browser.
- [ ] A workspace with reports off shows no offer, and the API refuses a report with `403 voice_reports_off`.
- [ ] The person sees their reports in profile settings, plays and deletes them; deletion removes the audio object
      and the text, and keeps only the consent record.
- [ ] Only operators can list or play other people's reports; each play is an `OperatorAction`. A workspace Owner gets
      `403`/`404` on every operator route, on every surface.
- [ ] The retention job deletes audio by day 90 (selected at 89 days) and on close, text at 12 months, and both with
      the account or the workspace.
- [ ] EN and DA; keyboard and screen reader (Play, Send, Don't send are reachable and announced); 360 px phone.
- [ ] The parity test passes, with the opt-outs above. `--yes` doesn't send a CLI report.
- [ ] Privacy page updated and the owner's legal review done (manual step).

## Testing

- API (`VoiceReportTests.cs`): create with and without audio; size and length limits; daily limit → 429; workspace
  off → 403; person and workspace come from the session, a body that names another workspace is ignored; own list,
  audio and delete; another person's id → 404; operator list, play and status with `OperatorAction` rows; a
  workspace Owner can't reach operator routes; retention deletes audio and text at their deadlines and orphans; the
  consent record survives deletion with no audio or text; no call to a workspace's own key.
- Web (`voice.test.ts`, `VoiceCard.test.tsx`): offer on each trigger and not otherwise; no offer for a press too
  short to record; the buffer outlives an applied card until the Undo toast goes (at most 30 s) and no longer; Don't
  send drops it; close, next utterance and unload drop it; a typed miss gets the text-only offer; Send posts once; the "what is sent" text matches the payload fields.
- E2E (Playwright, `@flow:voice-report`, desktop and the `mobile` project): a not-understood utterance (fake
  microphone), play, Send, the report in profile settings, delete; an operator sees and plays a report; the
  workspace switch hides the offer.

## Manual steps

- The owner's legal review of the consent text (EN, DA), the privacy page changes and D3 (controller, basis, not
  biometric).
