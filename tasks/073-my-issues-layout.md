---
title: 'Task 073: My issues that are readable on wide screens and phones'
description: >-
  My issues (Mine opgaver) squeezes each issue into one short line: on wide screens the state sections sit two or
  three side by side, and on a phone the key, type, due date and hours take most of the row. A new layout gives the
  title room, or shows less at a time. From QA on 2026-12-18; prototypes first.
status: 'Todo: prototypes first'
phase: 1
depends_on: ['007']
purpose: 'Implementation spec for task 073.'
---

# Task 073: My issues that are readable on wide screens and phones

## TL;DR

- **Why**: QA on 2026-12-18: on My issues the issues are squashed, on big screens and phones alike.
- **Cause** (`web/src/features/issues/MyIssues.tsx`):
  - The state sections are a grid of `xl:grid-cols-2 3xl:grid-cols-3`, so on a wide screen each section is a third
    or half of the page, and a row gets about 400–600 px.
  - Every row is one fixed-height line (`h-11`) holding priority, an 80 px key, the type tag, the title, labels (from
    `2xl`), the due date and the hours. The title is the only part that shrinks, and it truncates.
  - On a phone the same line is used, so the title gets what is left of 360 px after the key, type, date and hours.
- **What**: a layout where the title is readable: room for two lines of title, or fewer columns, or less shown at a
  time. Picked from prototypes.
- **Where**: `MyIssues.tsx`; the `Row` there is used only by this page.
- **Not**: what is on the page (every section: in progress, in review, to do, backlog, recently done) or the stats, remaining hours included; the project list.

## Scope

### 1. Prototypes first

Clickable prototypes in `prototypes/my-issues/` (AGENTS.md rule 11), each at 360 px, 1440 px and 2560 px, in Danish
and English, with realistic data: 25 open issues, Danish titles of 40–120 characters, labels, some due dates. The
owner's pick is recorded here before any `web/` code.

- **01 One column, two-line rows.** Sections stacked, never side by side, with a readable width (about 960 px) and
  the page centred. A row's first line is the title, wrapping to at most two lines; the second line is quiet
  metadata: project colour and key, type, labels, due, hours. On a phone the same, with labels hidden.
- **02 List and preview.** On wide screens, one list column on the left and the open issue docked on the right, so
  the extra width shows the issue rather than more columns. The list uses 01's rows; a phone shows the list only.
- **03 Focus tabs.** Show one section at a time (tabs: In progress, In review, To do, Backlog, Due soon, Done),
  with full-width rows and the full title. Less on screen at once, nothing cut off. The counts move onto the tabs;
  the remaining-hours total stays above them. On a phone the tabs scroll sideways, and an empty section has no tab.
- **04 Compact cards in a board.** Sections as columns, as on the board, but each card shows the title over up to
  three lines and only the due date and hours. On a phone the columns become 03's tabs.

**Recommendation**: 01, with 03's tabs on a phone. It is the smallest change, it fixes both causes (no side-by-side
sections, a title that wraps) and keeps every section in view on desktop. 02 is the better choice if people mostly
open issues from this page; the owner's use decides.

### 2. Rules for any pick

- The title is never cut to less than about 40 characters; when it has to be cut, hover and focus show it in full.
- The key stays visible, because people say it aloud and use it in voice commands.
- Keyboard navigation (`j`, `k`, arrows, Enter) and `scrollIntoView` keep working.
- Design-guide tokens only; row heights from the tokens, not fixed `h-11`.

## Acceptance criteria

- [ ] A prototype is picked by the owner and recorded here.
- [ ] At 360 px, 1440 px and 2560 px, a 100-character title shows at least two lines or in full.
- [ ] Keyboard navigation and opening an issue work as before.
- [ ] All strings through i18n (ADR-011).

## Testing

- Vitest: the row's layout states (long title, no due date, labels).
- Playwright: My issues at 360 px and 1920 px, a long title is readable, `j` and Enter open the issue.
