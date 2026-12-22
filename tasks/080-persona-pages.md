---
title: 'Task 080: Persona pages — one landing page per kind of customer'
description: >-
  The site gets five landing pages next to the default one, each written for one kind of prospect: developers who build
  with AI, teams who want standups and sprint planning recorded, people who want structure without typing, people
  who want European tech, and people who plan whether there are enough hands for the projects. Each page has its own
  hero, section order, meta description and social card, so the right link can be shared with the right person. Same Landing layout; the default page keeps today's hero and links to the
  five. Prototype in prototypes/persona-pages/.
status: 'In progress'
phase: 1
depends_on: ['053']
purpose: 'Implementation spec for task 080.'
---

# Task 080: Persona pages — one landing page per kind of customer

## TL;DR

- **Why**: Kupro has five kinds of prospect, and one hero cannot speak to all of them. A link shared with a developer
  who works with agents should open on agents, not on standups.
- **What**: five pages under `/for/<persona>` (EN) and `/da/til/<persona>` (DA). Each has its own hero (eyebrow,
  title, sub, CTA, mock), section order, meta description and OG image. The sections themselves are shared.
- **Default**: `/` keeps today's hero ("Nobody updates the tracker. It's up to date anyway.") and gets a row of five
  links, one to each page.
- **Not**: new product claims. Every line must be true today ([vision.md](../docs/vision.md),
  [branding.md](../docs/branding.md) voice rules: no hype, no "100 %").

## Personas

| # | Who | Their problem | EN / DA path |
|---|---|---|---|
| 1 | Developers who build with AI (like the Kupro team) | They work too fast for Jira, Azure DevOps or YouTrack to make sense, but the team must still know what they are doing | `/for/ai-developers` · `/da/til/ai-udviklere` |
| 2 | Teams who want standup and sprint planning recorded | Someone has to update the tracker after every meeting | `/for/standups` · `/da/til/standups` |
| 3 | People who want structure but would rather say it than type it, for example salespeople on the way back from a client, or people who find writing hard | Trackers expect a keyboard. Not tradespeople: they have specialised tools Kupro can't compete with (owner, 2026-12-22) | `/for/no-typing` · `/da/til/uden-at-skrive` |
| 4 | People who want European tech | US trackers and US AI vendors | `/for/eu` · `/da/til/eu` |
| 5 | People who plan people and projects | Whether there are enough hands for all the projects, from hour budgets and hours per project: hire, or is there room | `/for/capacity` · `/da/til/kapacitet` |

The copy for each page is in the prototype. Persona 1's hero is option C from the owner's review (2026-12-22):
"Build at your pace. Your team stays in sync." / "Byg i dit tempo. Teamet er stadig i sync."

## Decisions (owner, 2026-12-22)

- **D1 — Persona pages plus a default**, so each persona gets its own link to share.
- **D2 — Persona 1's hero is option C.**
- **D3 — A fifth persona**: people who plan whether there are enough hands for the projects ([delivery-plan.md](../docs/delivery-plan.md)).
- D4: copy and section order as in the [prototype](../prototypes/persona-pages/index.html) (accepted 2026-12-22). Persona 3
  uses salespeople on the way back from a client. The phone mock creates an issue with an assignee only: voice can't
  set a due date yet (task 036).

## Scope

1. **Copy**: a `personas` block in `site/src/i18n/en.ts` and `da.ts`, one entry per persona with its hero fields,
   meta title and description, and section order. Existing section copy is reused.
2. **Landing**: `Landing.astro` takes an optional persona. Without one it renders as today. With one it uses that
   persona's hero and mock, and renders the shared sections in the persona's order.
3. **Mocks**: persona 1 gets an activity feed (agent and CLI changes with who did them). Persona 3 gets a phone with
   the talk button and the change card. Persona 2 reuses the chores list. Persona 4 reuses the vendor list. Persona 5 reuses the capacity chart and adds hour budgets per project. Same
   rules as `hero.js`: finished as rendered, so it reads right without JavaScript.
4. **Pages**: five EN pages under `src/pages/for/`, five DA pages under `src/pages/da/til/`, with hreflang pairs, their
   own canonical, and entries in `sitemap.xml.ts`. Indexed: the heroes and section order differ, so they are not
   duplicates.
5. **Default page**: a "Who is it for?" / "Hvem er det til?" row under the hero, with five links.
6. **Social cards**: one OG image per persona and language from `scripts/brand-images.ts`, with the persona's title as
   the headline ([branding.md](../docs/branding.md)).
7. **Checks**: the site build, link check and Lighthouse budget pass for the new pages. Screenshots in EN and DA go
   in the PR.

## Progress

- [x] Spec and prototype (2026-12-22)
- [x] Owner picks copy and section order per page (2026-12-22)
- [x] Copy, Landing persona prop, mocks
- [x] Pages, sitemap, hreflang
- [ ] OG image per persona and language (`scripts/brand-images.ts`, Base `ogImage` prop)
- [x] Default page row, screenshots EN/DA
- [ ] PR: link check, Lighthouse
