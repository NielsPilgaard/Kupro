---
title: 'Task 036: Voice control'
description: >-
  Talk to Kupro anywhere, not only in meetings: push to talk to change issues (the meeting agent's operations),
  navigate ("open KUP-12", "show next sprint"), and dictate into any text field. For people who find spelling hard,
  have little time, or work in the field. Uses the AI budget, or the workspace's own key for unlimited use (ADR-022).
status: 'Done'
phase: 2
depends_on: ['035']
purpose: 'Implementation spec for task 036.'
---

# Task 036: Voice control

## TL;DR

- **What**: a push-to-talk button and a hotkey, everywhere in the web app, on desktop and phone. One utterance does
  one of three things:
  - **operations**: the meeting agent's six operations;
  - **navigation**: open, show, filter;
  - **dictation**: text into the focused field.
- **Who for**: anyone, but chiefly people who find spelling hard (dyslexia), people short on time, and people in
  the field with a phone in one hand. Minimal friction is the requirement: no setup, and nothing to learn first.
- **On what**: the `transcription` and `voice-commands` capabilities from
  [task 035](../035-ai-connections.md) ([ADR-022](../../docs/adr/ADR-022-ai-providers-byok.md)).
  - Without a workspace key: Kupro's key, drawing on the same monthly AI budget as meetings
    ([ADR-013](../../docs/adr/ADR-013-seats-billing.md)).
  - With one: unlimited.
- **Order**: product scope change, prototypes and the owner's pick are done (01 and 03, see
  [Prototypes](#prototypes-before-any-web-code)). The API, the preference, the CLI and the web are built (see
  [Progress](#progress)), the Playwright run on a 360 px phone passes, and release to card is p50 0.35 s.

## Progress

- [x] API (`Features/Voice`): `POST …/voice/interpret` (text) and `POST …/voice/interpret/audio` (WAV) return one
      interpretation: `operations` in the meeting proposal shape (target issue, candidates, before/after with display
      values, confidence, `held` reasons, and the `update`/`undo`/`create` bodies for the issue endpoints), `navigate`
      (a structured `VoiceTarget` checked against the workspace), or `none` with a `reason`. `POST …/voice/transcribe`
      is dictation with an optional `tidy` suggestion. Interpreting changes nothing.
- [x] Model: `voice-commands` through `AiRouter` with its own JSON schema (the meeting operations plus `navigate`),
      behind the `IVoiceInterpreter` seam. Keyword fallback (`KeywordVoiceInterpreter`: the meeting rules plus EN/DA
      place patterns, "this one" as the issue on screen) when nothing serves it, the own key is refused, Kupro's
      budget is spent, or the vendor fails. Issue references are matched by our own search, shared with the meeting
      agent (`Meetings/ProposalValues.cs`, moved out of `MeetingService`).
- [x] Tidy-up is checked on the server: the same words in order, each spelled at most a third differently; anything
      else is dropped, so a person's words are never rewritten.
- [x] Budget and keys: audio and tokens are metered like meetings and draw from the same monthly budget on Kupro's
      key; `409 ai_budget_spent` for audio over budget; a workspace's own key skips the budget; a refused own key
      gives `409 ai_connection_rejected` for audio and keyword reading for text, and never borrows Kupro's key.
- [x] Preference: `voiceButton` (`topBar` default, `thumb`) and `voiceAutoApply` on the user, in `GET`/`PATCH /me`
      and `kupro me update --voice-button --voice-auto-apply`.
- [x] CLI: `kupro say "<text>"` shows the changes, asks (or `--yes`), and applies through the issue endpoints.
      Parity: MCP opts out of all three operations; the CLI opts out of the two audio ones.
- [x] Web (`web/src/features/voice`): the two button styles by preference, hold Ctrl+Space with either, a short tap
      or the keyboard latches the microphone; the card (01) or bottom sheet (03) with the diff, held reasons,
      candidate picking, Enter to apply, Escape to close, Undo in the toast; "apply without asking" for sure changes;
      navigation through the router; dictation at the cursor of the focused field with "Tidy up?" as a word diff;
      over-budget, rejected-key, no-speech-model and microphone-denied states with typing as the fallback; a
      live region announces listening, thinking and the result; profile settings for both preferences. EN and DA.
      Applied changes are sent with `X-Kupro-Client: voice`, so the feed says "via voice".
- [x] Tests: `VoiceTests` (API, budget, own and refused keys, dictation, nothing stored, preference, `kupro say`),
      `VoiceInterpreterTests` (keyword reader EN/DA, model parsing, the tidy-up guard), web `voice.test.ts` and
      `VoiceCard.test.tsx`.
- [x] The .NET integration tests run and pass (2026-11-27, with the full suite in Release). The first run found two
      budget bugs from the per-feature ledger rows, fixed on merge: the budget check now sums Kupro's rows, and the
      80/100 % warnings claim only the meetings row (regression test in `VoiceTests`).
- [x] Release to card on Scaleway defaults, measured 2026-12-24 with `scripts/voice-latency.ps1`: **p50 0.35 s, p95
      1.1 s**, 52 of 53 cards within 3 s ([report](../../artifacts/voice-eval/2026-12-24-latency.md)). 20 commands in
      English and Danish, three times each, spoken by Windows' voices into the real app on a laptop stack. Commands the
      model read: p50 0.8 s. The one card over 3 s (3.3 s) waited for the model's 3 s timeout and then showed the offline
      reading. The 7 utterances without a card were all Danish: 6 where the synthetic voice's "kup" was misheard
      ("Kutni", "Dropkudbudde"), and one ("kod 4") that took 3.3 s and read nothing. How well real Danish speech is
      heard is [task 048](../048-voice-understanding.md)'s recordings. Production's network path is not in these numbers.
- [x] Playwright on a 360 px phone and with the keyboard (2026-12-02): the `mobile` project (Galaxy S8, touch,
      `*.mobile.spec.ts`) runs `voice.mobile.spec.ts` (`@flow:voice-phone`): thumb button chosen in settings, tap to
      latch, the bottom sheet, typing instead, apply, undo, dismiss, "open KUP-12", and dictation with "Tidy up?" (the
      speech model's answer stood in by a route; the stack has none). `voice.spec.ts` (`@flow:voice`) does the same
      with the keyboard only: hold Ctrl+Space, Enter on the Talk button, Enter applies, Escape closes, checking the live
      region and `aria-pressed`. Chromium's fake microphone records the utterance. The run found and fixed:
  - the top bar was 430 px wide at 360 px, so the phone widened its layout viewport and the thumb button sat off
    screen: Start meeting and New issue are icon-only below `sm`, and the top bar is tighter;
  - the dictation sheet covered the thumb button, so a latched microphone couldn't be stopped until the 25 s limit:
    the button sits above the sheet while listening;
  - the list's Enter shortcut swallowed Enter on the Talk button and on Apply (and on every focused button on a list
    page): `useShortcuts` now leaves Enter on a focused button or link to that control, issue rows excepted;
  - holding Ctrl+Space while the page was still loading could lose the key-up (data arriving re-registered the
    listeners and forgot the key was held), leaving the microphone open: the held state now outlives that;
  - with the microphone off (no speech model, budget spent, refused key), focus stayed on the Talk button and the
    live region said "That didn't work. Try again.": the "Or type it" field takes focus, and the reason is announced.
- [x] What was said on the activity entry: the web sends the operation's words in `X-Kupro-Said` (percent-encoded)
      next to `X-Kupro-Client: voice`; the API keeps it on the entry (`activity.said`, 1000 characters) only for the
      voice surface, and the feed returns it as `said`, quoted under the change. A voice comment needs no quote: its
      body is what was said.

Different from the spec, on purpose:

- **Audio has its own path**: `voice/interpret/audio` next to `voice/interpret`, as meetings have `/audio` next to
  `/transcript`. One path with two content types can't be one OpenAPI operation, and the CLI's generated client
  needs the JSON one.
- **Ledger**: `meeting_usage` gets a `feature` column (`Meetings`, `Voice`) in its key rather than a `capability`
  column: transcription serves both features, so only the feature tells the meeting agent and voice control apart
  (ADR-022 decision 5). The budget, the 80 %/100 % warnings and the AI settings' usage sum both; the warnings are
  claimed on the meetings row.
- **Apply without asking** is stored on the user (`voiceAutoApply`), like the button style, so it follows the person
  across devices.
- **What was said** comes in a header, not in the issue request bodies, which every surface shares. It stays on the
  entry like a comment does, rather than being cleared with a meeting transcript: the person said it to make that
  change.
- **Navigation targets**: issue, my issues, a project's list or board (optionally one person's issues: the project
  route gained an `assignee` search parameter), sprints (with the sprint asked for), and the delivery plan.

## Scope

### Push to talk

- Two button styles, each person's choice (owner's pick, 2026-11-27):
  - **Top bar mic** (prototype 01, the default): a Talk button next to search on every screen; results drop down as a
    card under the top bar.
  - **Thumb button** (prototype 03): a large round button within thumb reach on every screen; results in a bottom
    sheet with big buttons and large text.
- The style is a per-person preference beside language and time zone (`voiceButton: topBar | thumb`), set over the
  API (`PATCH /me`), the CLI and in profile settings.
- Onboarding asks once: "Do you want to talk to Kupro?" Yes sets the thumb button; no keeps the top bar mic. Kupro
  has no onboarding yet, so the first run itself is [task 037](037-onboarding.md); this task builds the preference
  it sets, and profile settings to change it.
- A hotkey (hold to talk, release to send) on desktop, with either style. No always-on listening.
- Audio is one utterance cut by the browser (`web/src/lib/microphone`), sent as 16 kHz WAV, kept in memory, and dropped
  after transcription, as in meetings ([ADR-015](../../docs/adr/ADR-015-meeting-agent-vendors.md) IMP-004).
- Language: the user's UI language by default. The workspace's meeting languages decide which are offered.

### Operations

- Uses the meeting agent's operations: state, sprint, assignee, estimate, comment, create issue. Issue references
  are matched by our own search, never by the model; the issue on screen counts as "this one".
- A confirmation card shows the diff. One tap or Enter applies it, and the result can be undone.
  - The user can turn on "apply without asking" for themselves.
  - Even with that on, the cases that full auto holds back are still held: low confidence, an ambiguous reference,
    a destructive operation, creating an issue.
- Changes record the user as actor, via voice, with the transcript as the snippet in the activity feed.

### Navigation

- "Open KUP-12", "show next sprint", "my issues", "board for project X", "filter by Anna". The API returns a
  structured target (route plus filters), never a URL from the model. The web router carries it out; nothing changes
  on the server.

### Dictation

- With a text field focused (comment, description, title), speech is inserted at the cursor.
- An optional "tidy up" pass fixes punctuation and spelling and nothing else. It is shown as a suggestion the user
  accepts, so their words are never silently rewritten.
- Markdown fields keep Markdown. Dictation never runs an operation; it is chosen by the focused field, not guessed.

### API, CLI, MCP

- `POST api/v1/workspaces/{workspace}/voice/interpret`: audio or text in, one interpretation out:
  - `operations`, with proposals in the meeting shape;
  - `navigate`, with the target;
  - `none`, with the reason.

  Text input is for testing and for the CLI.
- `POST …/voice/transcribe`: audio in, text out (dictation), with an optional `tidy` flag.
- The usage ledger gets `Capability = voice-commands` and `transcription`. Over budget gives
  `409 ai_budget_spent`. A rejected own key gives `409 ai_connection_rejected` (task 035).
- CLI: `kupro say "move KUP-12 to next sprint"` runs `interpret` with text and applies after confirmation, the same
  flow as the web.
- MCP and the rest of the CLI ([ADR-001](../../docs/adr/ADR-001-agent-parity.md)):
  - MCP: an explicit opt-out for `interpret` and `transcribe`. Agents already call the operations directly, and
    natural language to an agent's own tools adds nothing.
  - Navigation and audio are web-only: an explicit opt-out for the CLI and MCP.

### Accessibility and friction

- Reachable by keyboard and screen reader. The button's state (idle, listening, thinking) is announced, not only
  coloured.
- Works one-handed on a 360 px wide phone. A mistaken utterance costs one tap to dismiss.
- Errors say what to do next in the brand voice ([branding](../../docs/branding.md)), in EN and DA.
- Opening the app on a phone and talking needs no setup beyond microphone permission.

### Prototypes (before any `web/` code)

- [prototypes/voice-control/](../../prototypes/voice-control/index.html) has three directions (01 top bar mic, 02 voice in
  the command palette, 03 thumb button). **Pick (2026-11-27): 01 and 03, as a per-person setting** (see
  [Push to talk](#push-to-talk)): both are valuable, so neither replaces the other. 02 is not built. Each covers:
  - the button on desktop and on a phone;
  - an operation's card;
  - navigation;
  - dictation in a comment, with "tidy up";
  - over budget, and a rejected key.

## Acceptance criteria

- [x] Saying "move KUP-12 to next sprint" shows a card with the diff within 3 s of release (p50, Scaleway defaults),
      and one tap applies it with undo. (Card, apply and undo tested; p50 0.35 s, see Progress.)
- [x] Saying "open KUP-12" opens the issue. A navigation target the user can't see (another workspace, no access) is
      never produced.
- [x] Dictating into a comment inserts the text at the cursor. "Tidy up" changes only spelling and punctuation, as a
      suggestion.
- [x] Danish and English both work for all three kinds.
- [x] Without a workspace key, usage draws on the AI budget and stops at it. With one, there is no limit (shared
      tests with task 035).
- [x] Works with keyboard only and with a screen reader, and on a 360 px phone (Playwright mobile project).
      (`voice.spec.ts`, `voice.mobile.spec.ts`; the screen reader checked as the live region and button states.)
- [x] The parity test passes, with the opt-outs above.
- [x] Audio is never stored. A test asserts nothing about an utterance outlives the request.

## Open questions

- **OQ-1**: A model for voice commands. They are short, single utterances, so a faster model than the meeting
  extractor may hold the 3 s target. Run the ADR-015 IMP-006 style spike on command samples; a different default
  model is a change to the provider registry entry, not code. Answered 2026-12-24: the default holds the target, no
  other model needed.
- **OQ-2**: The PWA or home-screen install for field use (offline is out of scope; the vendors are online).
- **OQ-3**: The app has no phone navigation: the sidebar is hidden below `sm` and nothing replaces it, so on a phone
  voice ("open", "show"), links and the issue panel are the only ways around. Found by the 360 px run. A phone shell
  is a major UI change, so it starts as prototypes and the owner's pick (AGENTS.md rule 11), as its own task:
  [task 042](042-phone-navigation.md), done: a bottom tab bar with a "Go to" sheet as More (prototype 04).

## Out of scope

- Always-on wake words ("Hey Kupro").
- Chat or questions answered from data ("what's blocking the sprint?"); still out of v1
  ([product.md](../../docs/product.md)).
- Voice in the CLI beyond text (`kupro say` takes text).
