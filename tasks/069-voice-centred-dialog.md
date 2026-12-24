---
title: 'Task 069: Voice results in a centred dialog instead of the bottom sheet'
description: >-
  The thumb style's results, including sending a failed recording, move from the full-width bottom sheet to a
  compact dialog in the middle of the screen, as the owner decided after QA on 2026-12-18. One prototype confirms
  size and content before the web change.
status: 'Todo: prototype first'
phase: 2
depends_on: ['036', '059']
purpose: 'Implementation spec for task 069.'
---

# Task 069: Voice results in a centred dialog instead of the bottom sheet

## TL;DR

- **Why**: QA on 2026-12-18 found that the bottom sheet that opens when a voice command needs an answer is huge and
  clunky (up to 80 % of the height, full width, large text), worst when the recording went wrong and has to be sent
  in ([task 059](completed/059-voice-reports.md)).
- **Decision (owner, 2026-12-18)**: a dialog in the middle of the screen, like a modal, replaces the bottom sheet.
  This changes [task 036](completed/036-voice-control.md)'s pick of prototype 03 for the results only. The thumb button
  stays.
- **What**: the same content as the sheet (diff, held reasons, candidates, apply, the report offer and consent) in a
  compact, centred dialog, on desktop and phone.
- **Where**: `web/src/features/voice/VoiceCard.tsx` (the `thumb` branch of the container classes, line ~66) and
  `VoiceReport.tsx`; `prototypes/voice-control/`.
- **Not**: the top bar style's card, which already sits centred under the top bar; what voice understands; the
  report's consent wording (passed legal review on 2026-12-15, so it stays word for word).

## Scope

### 1. Prototype

- `prototypes/voice-control/04-centred-dialog.html`, built on 03, with the same bar (Device, Language, Theme). States:
  a sure change, a held change with candidates, not understood with the report offer, the consent block expanded,
  and sent.
- The owner checks size and text size on a 360 px phone and on desktop, and the pick is recorded here before any
  `web/` code changes (AGENTS.md rule 11).

### 2. The dialog

- Centred, `max-width` about 480 px, at most about 60 % of the height and scrolling inside, with a dim backdrop. The
  text size is the normal body size, not the sheet's `text-lg`; the buttons keep a thumb-sized height on a phone.
- The report flow stays one line that expands (059 prototype 01). The playback and "what is sent" sit inside the
  dialog, and Don't send folds back into the line.
- Enter applies, Escape and a backdrop press close it, focus is trapped and returns to the thumb button.
- The top bar style gets the same compact report block, so the two styles don't drift.

## Acceptance criteria

- [ ] A prototype is picked by the owner and recorded here.
- [ ] The thumb style shows results in the centred dialog; the bottom sheet is gone.
- [ ] The failed-recording flow fits without scrolling on a 360 × 640 phone in the collapsed state.
- [ ] The keyboard rules of 036 (Enter, Escape, Undo in the toast) still hold; the 360 px and keyboard Playwright
  runs pass.

## Testing

- Update `VoiceCard.test.tsx`, `VoiceReportFlow.test.tsx` and the voice Playwright runs for the dialog.
