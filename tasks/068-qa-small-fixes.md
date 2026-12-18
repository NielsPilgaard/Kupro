---
title: 'Task 068: QA fixes: close the issue panel from outside, full label names'
description: >-
  Two small fixes from QA on 2026-12-18: a click outside the open issue panel closes it, and a cut-off label shows its
  full name on hover and focus, and in a list on click. No prototype: small changes to existing screens.
status: 'Todo'
phase: 1
depends_on: ['007']
purpose: 'Implementation spec for task 068.'
---

# Task 068: QA fixes: close the issue panel from outside, full label names

## TL;DR

- **Why**: QA on 2026-12-18 found that the issue panel stays open until Escape or its close button, and that long
  label names are cut off with no way to read them.
- **What**: an outside click closes the panel; labels show their full names.
- **Where**: web only: `app/AppShell.tsx` and `features/issues/IssuePanel.tsx`, and `LabelPill` and `Labels` in
  `components/ui.tsx`.
- **Not**: the panel's layout ([task 046](completed/046-ui-review-prototypes.md)); label colours or editing.

## Scope

### 1. A click outside the issue panel closes it

The panel is a column beside the page (`AppShell.tsx`, `search.issue`). Today only Escape and the close button
close it.

- A pointer press on the page outside the panel closes it, the same way Escape does: `issue` leaves the URL.
- A press on another issue row or board card opens that issue instead, as today, without the panel closing and
  opening again.
- These don't close it: presses inside a popover, picker, dialog, toast, the voice card or the command palette (they
  render outside the panel's DOM), a text selection that starts inside the panel, and the sidebar's collapse button.
- An edit in progress (title, description, a comment draft) is kept the way it is kept today when the panel is
  closed by Escape. If that would lose typed text, the outside click doesn't close the panel while the editor has
  unsaved text.
- On a phone the panel covers the page, so nothing changes there.

### 2. Full label names

`LabelPill` truncates at `max-w-32` and has no title, and `Labels` shows at most two, then `+N`.

- A cut-off pill shows its full name in a tooltip on hover and on keyboard focus, using the design guide's tooltip,
  not a bare `title`. It is focusable only when it is cut off.
- `+N` lists the hidden labels on hover, and a click or Enter opens a small popover listing all of them.
- In the issue panel, where there is room, labels wrap instead of truncating.

## Acceptance criteria

- [ ] A click on the page outside the panel closes it; a click on another row or card switches to that issue.
- [ ] Clicks in popovers, pickers, dialogs, toasts, the voice card and the palette leave the panel open.
- [ ] No typed text is lost by an outside click.
- [ ] A cut-off label shows its full name on hover and focus; `+N` lists the rest; the panel wraps labels.
- [ ] Tooltip strings go through i18n (ADR-011); no new hex or font names (design guide).

## Testing

- Vitest: the outside-click rule (outside, row, popover, unsaved text) and the label tooltip and `+N` list.
- Playwright: open an issue, click the page outside it, the panel closes; click a second row, it switches.
