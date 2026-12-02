---
title: 'Task 042: Phone navigation'
description: >-
  On a phone the sidebar is hidden and nothing replaces it, so only voice, links and the issue panel move you around.
  Give phones a way to every place the sidebar has, and leave the desktop sidebar as it is. Three prototype directions
  (drawer, tab bar, "Go to" sheet) wait for the owner's pick. Found by task 036's 360 px run (036 OQ-3).
status: 'Todo'
phase: 2
depends_on: []
purpose: 'Implementation spec for task 042.'
---

# Task 042: Phone navigation

## TL;DR

- **Why**: below `sm` (640 px) the sidebar is `max-sm:hidden` with nothing in its place. Task 036's Playwright run on
  a 360 px phone found it ([036 OQ-3](036-voice-control.md)): search, My issues, the plan, sprints, the projects,
  members, settings and sign out cannot be reached by tapping.
- **Prototypes**: [prototypes/phone-nav/](../prototypes/phone-nav/index.html), three directions (AGENTS.md rule 11):
  01 drawer, 02 bottom tab bar, 03 a "Go to" button that opens one sheet with everything and search.
- **Next**: the owner picks one; record the pick here before any `web/` code.
- **Rule**: desktop does not change. Every place in the sidebar is reachable on a phone, with the same names
  (`nav.*` in the locale files); the role rules stay (owner-only pages, guests without My time).

## Scope

- The picked direction in the app shell, below `sm` only, beside the existing `Sidebar` (no second list of pages:
  both read from one list).
- Works with both voice button styles from task 036. The thumb button and the navigation must not cover each other
  or the last row of a list.
- Keyboard and screen reader: the way in is a button with its expanded state, the navigation is the `Main`
  landmark, Escape closes, and focus returns to the control that opened it. Targets at least 44 px.
- The issue panel on a phone already fills the screen. With a bar (02) the bar stays visible over it; otherwise
  Back closes it.
- `helpers.ts` `signInToProject` finds the shell on a phone by the Talk button (task 036); switch it to the
  navigation once there is one.

## Acceptance criteria

- [ ] The owner's pick is recorded here.
- [ ] On a 360 px phone (the Playwright `mobile` project) every sidebar destination is reachable by touch, tested in
  a `*.mobile.spec.ts` with a `@flow:` tag and the flow in `flows.ts`.
- [ ] Nothing is wider than the phone, and the thumb button stays on screen and clear of the navigation.
- [ ] Keyboard only and with a screen reader: open, move, choose, Escape, focus back.
- [ ] The desktop sidebar and its `[` shortcut are unchanged.

## Open questions

- **OQ-1**: Which direction? The prototype index compares taps, screen space and thumb reach.
