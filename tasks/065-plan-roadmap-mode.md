---
title: 'Task 065: Roadmap mode for the delivery plan'
description: >-
  A display mode of the delivery plan for stakeholders: epics and features as bars with milestones, state and
  progress, without the capacity band, budget or editing chrome, and a print layout. Same data, a URL flag, no new
  entity. Prototypes first.
status: 'Todo'
phase: 1
depends_on: ['011']
purpose: 'Implementation spec for task 065.'
---

# Task 065: Roadmap mode for the delivery plan

## TL;DR

- **Why**: the delivery plan answers "do we have the people?". Stakeholders ask "what lands when, and how far along
  is it?". They get lost in the capacity band, deficit colours and hour budget, so the lead keeps a separate roadmap
  sheet for them, and it drifts.
- **What**: `?mode=roadmap` on the plan: the same rows and bars, milestones prominent, progress and state on each card,
  capacity and budget hidden, read-only. A print layout for a one-page roadmap.
- **Where**: `web/src/features/plan/PlanPage.tsx` and a print stylesheet. No API change.
- **Not**: a public or anonymous link (a separate decision: an unauthenticated view is a new security surface), a
  separate roadmap entity, custom colours per card, a PDF renderer on the server.

## Scope

### 1. Prototypes first

A stakeholder-facing mode, so 2–3 clickable prototypes in `prototypes/plan-roadmap/` (AGENTS.md rule 11), using a
realistic plan: 6 epics, 30 features over 18 months, 3 milestones, a mix of done, in-progress and undated features.
The owner's pick is recorded here before any `web/` code.

### 2. Roadmap mode

- Toggle in the plan toolbar; the URL carries it, so the link a lead sends opens in roadmap mode.
- Hidden: capacity band, per-project capacity and budget, deficit colours, create-by-drag.
- Shown: project › epic › feature rows, bars with state and progress ("5 of 8 done"), milestones as labelled lines
  across all rows, a "today" line, undated features in a short list under their epic.
- Read-only: no drag. Clicking a card opens the issue panel as today.
- Guests see roadmap mode by default.

### 3. Print

- `@media print`: landscape, the visible horizon fitted to the page width, row labels repeated on each page, no
  toolbar. A4 and A3 checked in Chrome and Edge.

### 4. Parity

Display only; no new operation ([ADR-001](../docs/adr/ADR-001-agent-parity.md)). `get_plan` already returns the cards;
`kupro plan --roadmap` prints epics and features with dates, state and progress as a text table, for agents and
scripts that publish a roadmap elsewhere.

## Acceptance criteria

- [ ] The owner's prototype pick is recorded in this file.
- [ ] A link with `?mode=roadmap` opens without capacity, budget or editing affordances; a guest lands there by default.
- [ ] Milestones, today line, state and progress read at a glance on a 30-feature plan.
- [ ] Printing the plan in roadmap mode gives a readable one-page A3 for a 12-month horizon.
- [ ] `kupro plan --roadmap` lists the same features and progress as the screen.
- [ ] EN and DA; tokens only.

## Testing

- Web: mode toggle from URL, hidden elements, guest default, read-only.
- E2E: `@flow:plan-roadmap`, plus a print-media screenshot check.
