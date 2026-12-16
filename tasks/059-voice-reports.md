---
title: 'Task 059: Voice reports — send a failed push-to-talk recording to Kupro, with consent'
description: >-
  When a push-to-talk command goes wrong (not understood, wrong reading, undone, timed out), the person can send that
  one recording to Kupro with an explicit, per-recording yes. The browser keeps the last utterance in memory only so it
  can be sent; nothing is stored unless the person says so. Operators listen in the backoffice and may rewrite it as a
  text corpus case (task 048). Audio and text are deleted within 30 days. The person can see and delete what they sent.
status: 'In progress'
phase: 2
depends_on: ['036', '048', '040']
purpose: 'Implementation spec for task 059. Decisions settled with the owner 2026-12-14; prototype 01 picked 2026-12-15. Built; legal review passed 2026-12-15; on by default; telling workspace Owners before the merge is a manual step.'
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
- **Not**: meeting audio, dictation, always-on capture or a blanket "always send", sending anything that worked,
  storing audio for every utterance, audio in the repo, training any model on reports, transcribing a report again,
  speaker identification.
- **Answers**: the open question in [task 048](048-voice-understanding.md#open-questions) ("send a not-understood
  utterance to Kupro, opt-in"), for audio and text, one recording at a time.

## Decisions (owner, 2026-12-14)

- **D1 — One recording, one yes.** Consent is per recording, given by tapping Send after seeing what is sent. No
  standing "always send my failures" setting. The offer is one quiet link on the card, never a pop-up, so there is no
  personal "don't ask again" setting either.
- **D2 — Nothing is stored before the yes.** The browser keeps only the last utterance, in memory, for as long as
  its offer can still be made (§1): while its card is open, and after an applied change until the Undo toast goes. It
  is dropped when the card closes, the next utterance starts or the page unloads, whichever is first. Don't send
  doesn't drop it: the question folds back into the link while the card is open (owner, 2026-12-15). The voice
  endpoints still keep nothing ([ADR-015](../docs/adr/ADR-015-meeting-agent-vendors.md) IMP-004, task 036's "audio is
  never stored" test stays as it is). A report is a second, separate upload made only after consent.
- **D3 — Kupro is the controller for reports**, on consent (GDPR Art. 6(1)(a)), for one purpose: better voice
  understanding. Reports feed tests and the reader's rules and prompts, and **never train any model**, ours included.
  Not used to identify speakers, so not biometric data in the Art. 9 sense.
- **D4 — The workspace can say no.** An Owner can switch the offer off for everyone in the workspace
  (`voiceReports: allowed | off`, default `allowed`). Owners are told about the feature and the switch before it goes
  live. Off hides the offer; it doesn't delete reports already sent (each person still can).
- **D5 — Operators only, every listen logged, no agents.** Only a signed-in `kupro-operator` can list, open, play or
  download a report, in the backoffice or the CLI, each as an `OperatorAction`. MCP gets counts only: an operator's
  agent may run on a model outside the EU (D7). Owners never see who sent reports, nor how many (in a small team a
  count can point at a person).
- **D6 — 30 days, audio and text, hard.** Both are deleted by day 30 (§3), or sooner when an operator closes the
  report; no extension. A report may be rewritten by hand as a corpus case (task 048) with the fixture's fictional
  names and titles. The repo is public, so the consent text says the rewritten sentence may be published.
- **D7 — EU only, and no vendor.** Reports are stored in OVHcloud Object Storage
  ([ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md)). Operators only listen: the audio is never transcribed again,
  and nothing is replayed against the person's workspace. A reading miss is re-checked by its corpus case. For a
  transcription miss that still matters, the owner records the rewritten sentence (048's recording script).
- **D8 — Prototype first** (AGENTS.md rule 11): `prototypes/voice-report/`, before any `web/` code. Prototypes, API,
  CLI and web ship in one PR; the web part comes last, after the pick.
- **D9 — Readings carry no workspace content.** The workspace's data is the customer's (DPA), and a member can't
  consent for the employer or a colleague. A reading is stored as operation, confidence, holds and issue key, or as the
  view: never titles, names, values or what the field was before. Only the spoken words and the note can hold a name.
- **D10 — Text lives beside the audio.** The transcript, readings and note are one JSON object in Object Storage, not
  in Postgres: database backups keep 35 days ([ADR-016](../docs/adr/ADR-016-postgres-backups.md)), so text there would
  outlive the promise, and a restore would bring back what a person deleted. Postgres holds metadata only, and lists
  show no transcript.
- **D11 — Always offered.** `VoiceReports:Enabled` is on unless set to `false` (owner, 2026-12-16): the ability to send
  is always there, and consent per recording is unchanged, so nothing is sent without the person's yes. A workspace
  Owner can still turn the offer off for their workspace.
- **D12 — Commands only.** Dictation is free text, more sensitive, and can't become a command case.

## Scope

### 1. When the offer appears

The offer shows on the voice card (top bar style) and the bottom sheet (thumb style) when an utterance went wrong:

| Trigger | Reading or event |
|---|---|
| Not understood | `none` with `notUnderstood` or `notFound` |
| Nothing heard | a recording long enough to keep, but the transcript came back empty |
| Wrong reading | the person taps "That's not what I said" on an operations card (new, small link) |
| Undone | Undo from the toast after applying a voice change: the "undone" toast gains "Tell us what went wrong", which opens the offer |
| Slow or failed | the card shows a reading after the 3 s model timeout fell back, or the call failed: the offer is on that card |

Not offered when: the server or the workspace has reports off (D11, D4), it was dictation (D12), the recording is gone (D2: the offer ended, a new utterance
started, the page reloaded), the person is over the daily limit (§3), or the recorder kept nothing. A press shorter
than the minimum speech length gives `nothingHeard` with no recording (`recordUtterance().stop()` returns `null`), so
there is nothing to play or send; the recorder contract stays as it is.

Typed misses get a text-only offer: on the web, a miss typed in "Or type it" shows the same offer without Play and
without audio; in the CLI, `kupro say --report` (§4).

### 2. Consent and what is sent

One step, in place, no new page. The prototypes decide the form; every direction must have:

- **Play**, so the person can hear exactly what is sent. Offered, not required. Keyboard and screen-reader usable.
- **The consent text**, version 1 (the draft for the legal review; DA beside it, and a typed miss gets it without the
  recording lines):

  > **Send this recording to Kupro?**
  > We use it to make voice commands better, never to train AI models.
  > **What we get:** the recording, what Kupro heard and understood, the type of page you were on, your language,
  > browser and app version, and your note if you write one.
  > **Who hears it:** only Kupro's own team.
  > **How long:** we delete it within 30 days. You can delete it sooner in your settings.
  > We may publish the sentence as a test, with names and titles replaced.
  > Don't send it if other people can be heard.

- A short optional note ("What did you mean?"), typed, and a link to the privacy page section.
- **Send** and **Don't send**, equal weight. Nothing pre-ticked, no dark pattern, nothing in the app depends on the
  answer (consent must be freely given). Don't send sends nothing and folds the question back into the quiet link, so
  the offer stays while the card is open (the owner's change to prototype 01); closing the card drops the recording.
- After Send: a toast "Sent. Thank you." with a link to the person's reports.

Payload (`POST api/v1/workspaces/{workspace}/voice/reports`, JSON; the audio as base64 bytes, so every generated client
types it):

- `audio`: the utterance as recorded (16 kHz mono 16-bit WAV, ≤ 25 s); optional (text-only reports from typing).
  Anything else is refused.
- Beside it: trigger (§1), transcript, the one reading the card showed (D9's shape), route pattern (never IDs or query
  values, as in task 047), speech language, button style, browser and OS, app version, the latency, the optional note,
  and `consentTextVersion` with `consentTextLanguage` ([the texts](../docs/voice-report-consent.md)).
- The server checks D11, D4 and the limits, derives the person, workspace and UI language from the session (never from
  the body), keeps only D9's fields of a reading, and stores both objects under server-made keys.

### 3. API (`Features/Voice/Reports/`)

- `POST …/voice/reports` → `201` with the report id. `403 voice_reports_off` when the server (D11) or the workspace has
  them off. `429` over the limit: 10 reports a person a day, in configuration. `audio` is absent for a typed miss.
- `GET api/v1/me/voice-reports` → the person's own reports (date, workspace, trigger, status, the day it goes), newest
  first, paginated. `GET …/{id}` adds the text (D10); `GET …/{id}/audio` plays the person's own recording.
- `DELETE api/v1/me/voice-reports/{id}` → deletes the audio and the text now; keeps only the consent record (§5).
  This is also withdrawing consent.
- Workspace setting `voiceReports` (`allowed | off`) on the existing workspace settings endpoint, Owners only.
- Operator (`Features/Voice/Reports/`, `[Operator]`): `GET operator/voice-reports` (filters: trigger, language, status;
  metadata with days left), `GET operator/voice-reports/summary` (counts only), `GET …/{id}`, `GET …/{id}/audio`,
  `PATCH …/{id}` (status `new | fixing | closed`, "became a corpus case", a private note), `DELETE …/{id}`.
  `fixing` keeps the audio so the operator can listen again while working on it; `closed` deletes audio and text at once
  (the metadata row stays until day 29, so the counts hold). Operators see neither the sender nor the workspace. A
  recording with someone else's voice is deleted, not used. Every list, open, listen and change is an `OperatorAction`.
  A closed report's recording can't be played, even if a copy survived. The operator log an agent reads over MCP leaves
  voice report actions out (D5: counts only).
- Storage: a `voice_reports` table with `WorkspaceId` and `UserId` ([ADR-009](../docs/adr/ADR-009-multi-tenancy.md)),
  metadata only; `voice-reports/{workspaceId}/{reportId}.wav` and `.json` in Object Storage. Not in the workspace export
  (task 016): it is the person's, not the workspace's.
- Retention job (hourly): deletes what is 29 days old or older, so everything is gone by day 30 with a day's margin for
  an outage. It also deletes stored objects without a live report (a failed create, a database restore). It runs with
  the feature off too, so turning it off never strands a report. Consent records past 12 months go even with object
  storage off; reports don't. Nothing is marked deleted while its objects remain, or a database restore could bring a
  withdrawn report back: with storage off, deleting or closing a report answers 503, and the retention run fails (so
  the alert below fires) until storage is back. First run 5 minutes after start, so frequent deploys
  can't postpone it. Failed runs are logged as errors, and "Kupro voice report retention not running" alerts when no run
  has finished for 3 hours ([ADR-014](../docs/adr/ADR-014-observability.md)).
- Reminder: one email to Kupro's inbox when the oldest `new` report has 7 days left; no content, no names.
- Kupro has no account or workspace deletion yet (ADR-016 NEG-004). When it gets one, it deletes reports with it.
- Observability: `kupro.voice.reports{trigger, outcome}` counts `sent`, then `withdrawn` (the person), `closed` (an
  operator) or `expired` (counts only, never words), on the Usage dashboard. The daily limit counts consents, so a
  deleted report still counts that day.

### 4. Web, CLI, MCP

- **Web**: the offer and consent in `VoiceCard` and the bottom sheet; the microphone module keeps the last utterance
  in memory and drops it on close, on the next utterance and on unload; profile settings → Voice gains "Recordings you
  sent" (list, play, delete, when each goes); workspace settings → AI gains the `voiceReports` switch; the operator
  backoffice gains a Voice reports table (play, transcript, readings side by side, status, note). EN and DA, brand
  voice ([branding](../docs/branding.md)), testids on every control.
- **CLI** ([ADR-001](../docs/adr/ADR-001-agent-parity.md)): `kupro say` gains `--report`, offered after a not-understood
  or not-found reading (text only, same
  consent prompt in the terminal, `--yes` does **not** answer it: consent can't be scripted away). `kupro me
  voice-reports list|show|audio|delete <id>`; `kupro workspace update --voice-reports allowed|off` (Owners); `kupro operator
  voice-reports list|summary|show|audio|update|delete`. `workspace get` shows the setting; its value is null on a
  server that takes no reports.
- **MCP**: an explicit opt-out for sending reports (agents don't speak, and an agent can't give a person's consent) and
  for reading them (D5). The read-only `operator` tool gains `voiceReports`: the counts.
- **Audio upload**: web-only, as in task 036 (CLI and MCP opt-outs for audio).

### 5. Consent record

Each report stores who consented, when, from which surface, and the consent text version (EN and DA texts kept in
the repo, versioned). When the report is deleted (by the person, an operator or retention), a consent record stays:
person, time, version, deleted time, never audio or text. It proves the yes and the deletion, and goes 12 months after
the deletion (the legal review confirmed the period).

### 6. Docs

- The consent texts, by version: [voice-report-consent.md](../docs/voice-report-consent.md), with the privacy page
  wording and the reviewer's questions.
- Amend ADR-015 IMP-004 (and the voice line in ADR-022): audio is never stored, except a report the person chose to
  send (task 059), with D2 to D7 in short.
- Privacy page, EN and DA (`site/src/legal/*/Privacy.astro`, section "Talking to Kupro"): what a report holds, the
  purpose, consent as the basis, who listens, 30 days, the consent record, delete any time, never training, not used to
  identify anyone, EU storage, that a rewritten sentence may be published. Retention table rows. Drafted in the consent
  file; on the page since the owner's legal review (2026-12-15).
- ADR-013: operators may read a report's content, which the backoffice otherwise never shows (D5).
- Task 048: link this task from its open question and from "Closing the gap" step 2.
- Help: one paragraph on what "Send this recording" does.

## Prototypes

`prototypes/voice-report/`, self-contained, design-guide tokens, Device (desktop, 360 px phone), Language (EN, DA)
and Theme in the bar, built on the `prototypes/voice-control/` card and sheet.

| Question | Directions | Pick |
|---|---|---|
| The offer and consent on a miss | 01 an inline line under "not understood" that expands into the consent block in the card · 02 a second step in the card/sheet: play, what is sent, Send / Don't send · 03 a small dialog over the card, led by the playback | **01** (owner, 2026-12-15), with Don't send folding back into the link instead of hiding it |
| "That's not what I said" and the undo toast | in each of 01 to 03 | 01 |
| Recordings you sent (profile) and the workspace switch | 04 | 04 as drawn |
| Operator review: list, play, readings side by side, status | 05 | 05 as drawn |

## Built so far / Next

Built (2026-12-14 and 15, branch `feat/059-voice-reports`): everything above. The owner's legal review passed 2026-12-15, and its wording is on
the privacy page (EN, DA), naming the list as Settings → Voice, where it is in the app.

- API in `Features/Voice/Reports/`: intake, the person's own list, audio and delete, the operator routes with
  `OperatorAction` rows, the workspace switch, the hourly retention job (29 days, orphans, consent records after 12
  months), the reminder email, the metric. Migration `VoiceReports`. `VoiceReports:Enabled` in the AppHost, compose and
  runbook, on unless `false`.
- CLI, MCP, `VoiceReportTests.cs`; docs (consent file, ADRs, task 048, manual steps, dashboard panels).
- Web, to prototype 01: the offer and question in the card and sheet (`VoiceReport.tsx`), the utterance kept by
  `VoiceControl.tsx`, Settings → Voice "Recordings you sent" (`SentReports.tsx`), Settings → AI switch
  (`VoiceReportsSwitch.tsx`), Operator → Voice reports (`VoiceReportsView.tsx`). Unit tests and the
  `@flow:voice-report` Playwright flow (typed miss, as the E2E stack has no speech model).

Choices made while building:

- The audio goes as base64 in the JSON body, so every generated client types it.
- The daily limit is checked when Send is pressed: the browser doesn't know the count, so the offer shows and Send
  says the limit is reached.
- "Slow or failed" is offered when the call failed. A slow reading isn't marked by the API; its card already offers
  "not understood" or "That's not what I said".
- The browser's own audio player, for keyboard and screen readers. A stored recording loads only on Listen, so an
  operator opening a report isn't logged as listening.
- The web image gets the commit as `VITE_APP_VERSION`, sent as the app version.
- Sends from one person take a lock, so two at once can't pass the daily limit together.
- With no operator address set, the reminder marks nothing, so the email goes once the address is set.

Next: the manual step (telling Owners), then the owner merges PR #120; the deploy turns reports on (D11).

## Open questions

None for the owner: OQ-1 to OQ-5 were answered 2026-12-14 (30 days for both; no copy into Kupro issues; no standing
opt-in; no audio kept for measurement; no school default, as Kupro has none). The legal review (2026-12-15) kept
the consent text and the consent record's 12 months.

## Acceptance criteria

- [x] After "not understood", the card offers to send the recording; playing it plays exactly the utterance; Send
      stores one report with audio and text; Don't send stores nothing.
- [x] Without a tap on Send, nothing about the utterance reaches storage: task 036's "audio is never stored" test
      still passes, plus a test that closing the card, a new utterance and a reload drop the audio in the browser.
- [x] A workspace with reports off shows no offer, and the API refuses a report with `403 voice_reports_off`.
- [x] The person sees their reports in profile settings, plays and deletes them; deletion removes the audio object
      and the text, and keeps only the consent record.
- [x] Only operators can list or play other people's reports; each play is an `OperatorAction`. A workspace Owner gets
      `403`/`404` on every operator route, on every surface.
- [x] The retention job deletes audio and text by day 30 (selected at 29 days) and on close, orphaned objects, and the
      consent record 12 months after the deletion.
- [x] No transcript, reading or note is in Postgres; a reading with titles, names or values is stored without them.
- [x] With `VoiceReports:Enabled` set to `false`, nothing is offered and the API refuses.
- [x] MCP can read the counts and nothing else about reports.
- [x] EN and DA; keyboard and screen reader (Play, Send, Don't send are reachable and announced); 360 px phone.
- [x] The parity test passes, with the opt-outs above. `--yes` doesn't send a CLI report.
- [x] Privacy page updated and the owner's legal review done (2026-12-15).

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

- Done 2026-12-15: the owner's legal review of the consent text (EN, DA), the privacy page changes and D3
  (controller, basis, not biometric).
