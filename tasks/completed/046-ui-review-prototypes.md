---
title: 'Task 046: Readability and structure: text size, issue panel, new issue, admin navigation'
description: >-
  Prototype, pick and build four changes from the owner's 2026-12-07 review: a larger type scale, an issue panel
  where status and fields come before activity and relations are added through autocomplete, a more visual new-issue
  dialog, and a clearer admin section in the sidebar together with a structured members page. Prototypes first
  (AGENTS rule 11); the type scale is picked before the rest.
status: 'Done'
phase: 1
depends_on: []
purpose: 'Implementation spec for task 046.'
---

# Task 046: Readability and structure

## TL;DR

- **Why**: in the owner's review (2026-12-07) text read too small, the issue panel put activity before the fields that
  matter, the new-issue dialog was hard to scan, and the sidebar's admin links and the members page lacked structure.
- **What**: clickable prototypes in `prototypes/ui-review/`, the owner's pick recorded here, then the web change.
- **Where**: design-guide type tokens, `features/issues/IssuePanel.tsx`, `features/issues/CreateIssueDialog.tsx`,
  `app/nav.ts` and the shell, `features/members/MembersPage.tsx`.
- **Not**: the small fixes in [task 045](045-review-fixes.md); new API operations beyond what search already offers.

## Scope

### 1. Type scale (pick first)

The owner asked for text about 1.5× larger overall. That is a design-guide token change touching every screen, and
1.5× of today's body size is large for a dense tracker. One prototype shows the board and the issue panel at 1.125×,
1.25× and 1.5× with a toggle. The pick becomes the design guide's scale; the other prototypes use it.

### 2. Issue panel

- Status, assignee, priority, sprint, estimate and dates come first and read as fields, not as a list of key-value
  text; activity moves below them.
- Adding a relation: one combobox that searches issues by key or title (the existing search API, task 009) and
  shows status ring, key, type and title per hit. Replaces the free-text key input.
- The import block (ADR-019 other fields) keeps its place at the end of the description.
- Two or three layouts.

### 3. New issue dialog

Type, priority, status and assignee shown with their icons and colours (the same ones as on the board), as chips
or pickers, so the dialog can be read at a glance. Two or three variants.

### 4. Admin navigation and members page

- The sidebar's Members, AI and Settings links: grouped and ordered (workspace admin versus personal), two or three
  variants.
- Members page: sections for members, invites and guests, roles and seats in a table with clear columns; two
  variants. Prototyped together with the sidebar, as one navigation question.

## Picks

To be recorded here by the owner, per section, before any `web/` code. Open
[prototypes/ui-review/index.html](../../prototypes/ui-review/index.html); every file has the text-size switch in its bar,
and the size picked in 01 carries over to the others (they open at 1.25× until then).

| Section | Files | Pick |
|---|---|---|
| 1. Type scale | 01: 1× (today), 1.125×, 1.25×, 1.5× | **1.25×** (owner, 2026-12-08). Built: text steps, densities, icons, avatars and panel widths |
| 2. Issue panel | 02 fields first · 03 property rail · 04 summary and tabs (all with the relation search) | **04** summary and tabs (owner, 2026-12-08). Built: tiles, planning line, sticky tabs opening on Details, relation search (digits alone search the issue's project); the wide panel keeps the same layout |
| 3. New issue | 05 chips · 06 field grid · 07 everything visible | **05** chips (owner, 2026-12-08). Built, with sprint, labels and estimate chips and Create more |
| 4. Admin and members | 08 grouped sidebar, members in sections · 09 workspace menu, one members table · 10 one Settings area | **10** one Settings area (owner, 2026-12-08). Built: personal pages moved to `/w/:ws/settings/{profile,agents,voice,exports}` (`/settings` redirects there); members in tables per section. No “last active” column: the API has no such field |

The scales in 01 grow rows, buttons, the sidebar and the panel with the text (1.25×: base 16 px, rows 41 px,
sidebar 240 px, panel 640 px). The members prototypes include agents and imported people (placeholders, ADR-019),
which the page shows today.

## Done when

- [x] Prototypes for sections 1 to 4 in `prototypes/ui-review/`, design-guide tokens only.
- [x] The owner's picks recorded above.
- [x] Design guide updated for the type scale.
- [x] Built to the picks; EN + DA strings; Playwright run at 360 px and desktop for the changed screens.
- [x] `pwsh scripts/verify.ps1` passes.
