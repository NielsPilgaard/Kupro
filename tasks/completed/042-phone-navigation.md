---
title: 'Task 042: Phone navigation'
description: >-
  On a phone the sidebar is hidden and nothing replaces it, so only voice, links and the issue panel move you around.
  Give phones a way to every place the sidebar has, and leave the desktop sidebar as it is. Three prototype directions
  (drawer, tab bar, "Go to" sheet) and a fourth that joins two; the owner picked 04, the bottom tab bar with the "Go
  to" sheet as More, and it is built. Found by task 036's 360 px run (036 OQ-3).
status: 'Done'
phase: 2
depends_on: []
purpose: 'Implementation spec for task 042.'
---

# Task 042: Phone navigation

## TL;DR

- **Why**: below `sm` (640 px) the sidebar is `max-sm:hidden` with nothing in its place. Task 036's Playwright run on
  a 360 px phone found it ([036 OQ-3](../036-voice-control.md)): search, My issues, the plan, sprints, the projects,
  members, settings and sign out cannot be reached by tapping.
- **Prototypes**: [prototypes/phone-nav/](../../prototypes/phone-nav/index.html), three directions (AGENTS.md rule 11):
  01 drawer, 02 bottom tab bar, 03 a "Go to" button that opens one sheet with everything and search. After the owner
  leaned to 02, 04 joins them: 02's bar with 03's sheet as More.
- **Pick (2026-12-02): 04, the bottom tab bar with "Go to" as More**: My issues, Projects, Plan, Sprints, More. The
  places used most are one tap away and always in view, within thumb reach, for 60 px of screen; More opens the places
  visited last, the rest of the sidebar and a search field at the bottom. Built below `sm` in `web/src/app/TabBar.tsx`.
- **Rule**: desktop does not change. Every place in the sidebar is reachable on a phone, with the same names
  (`nav.*` in the locale files); the role rules stay (owner-only pages, guests without My time).

## Scope

- The picked direction in the app shell, below `sm` only, beside the existing `Sidebar` (no second list of pages:
  both read from one list).
- Works with both voice button styles from task 036. The thumb button and the navigation must not cover each other
  or the last row of a list.
- Keyboard and screen reader: the way in is a button with its expanded state, the navigation is the `Main`
  landmark, Escape closes, and focus returns to the control that opened it. Targets at least 44 px.
- The issue panel on a phone already fills the screen. With a bar (02, 04) the bar stays visible over it; otherwise
  Back closes it.
- `helpers.ts` `signInToProject` finds the shell on a phone by the Talk button (task 036); switch it to the
  navigation once there is one.

## What was built

- `web/src/app/nav.ts`: `useNav`, the one list of places (with the role rules) that the sidebar and the tab bar both
  read. The sidebar now renders from it, in the same order and with the same names.
- `web/src/app/TabBar.tsx`: the bar, fixed at the bottom below `sm`, the `Main` landmark there. My issues, Plan and
  Sprints are links; Projects and More open sheets above the bar (the bar stays visible, a second tap closes, Escape
  closes the sheet without closing an issue behind it, focus returns to the tab). More is the "Go to" sheet: up to
  three Recent places (kept in memory for the session, afresh on reload or in another workspace; the app keeps nothing
  in browser storage), then My time and Team time, the workspace pages, the other workspaces, Settings and Sign out.
  A search field at the bottom, by the thumb and not focused on open (the keyboard would cover the sheet), narrows to
  matching projects, pages and issues (the issue search, from two letters); Enter takes the first, and an issue opens
  in the panel where you are. It replaces 02's Search entry that opened the palette.
- `--tabbar` (tokens): the bar's height on a phone, 0 elsewhere. The content column, the issue and meeting panels,
  the thumb button and toasts add it, so nothing sits under the bar.
- Found by the run, fixed: Sprints (one tab per project) and the plan's milestone form made the page wider than the
  phone, which widens the layout viewport and the fixed bar with it. Top bar tabs now scroll sideways within 55 % of
  the bar, and the milestone form wraps. Start meeting had the same mic icon as Talk; it now shows people.
- `tests/e2e/tests/nav.mobile.spec.ts` (`@flow:phone-nav`).

## Acceptance criteria

- [x] The owner's pick is recorded here.
- [x] On a 360 px phone (the Playwright `mobile` project) every sidebar destination is reachable by touch, tested in
  a `*.mobile.spec.ts` with a `@flow:` tag and the flow in `flows.ts`.
- [x] Nothing is wider than the phone, and the thumb button stays on screen and clear of the navigation.
- [x] Keyboard only and with a screen reader: open, move, choose, Escape, focus back. The tabs and sheet toggles
  announce their state (`aria-current`, `aria-expanded`); the sheets are labelled dialogs.
- [x] The desktop sidebar and its `[` shortcut are unchanged.

## Open questions

- **OQ-1** (closed 2026-12-02): which direction? 04, the tab bar with "Go to" as More (first 02, then 04).
- **OQ-2**: `/settings` (your settings) and `/operator` sit outside the workspace shell, so they have no tab bar; on a
  phone the browser's back button leaves them. Fine while they are one-off pages; revisit if either grows.
