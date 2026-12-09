---
title: 'Task 050: Public site polish — language auto-pick, English meeting mock, standout features'
description: >-
  Three changes to the public site: pick Danish or English from the browser (English fallback, the language switch
  remembered), show the landing page's meeting mock in English on the English site, and make the four things that set
  Kupro apart (voice control, AI-native, speed, EU hosting) stand out. The first two are built; the third waits for
  the owner's pick among three prototypes.
status: 'In progress'
phase: 1
depends_on: []
purpose: 'Implementation spec for task 050.'
---

# Task 050: Public site polish

## TL;DR

- **Language auto-pick** (built): nginx redirects an English page to its Danish twin when the browser lists Danish
  first. The rules are in [ADR-017](../docs/adr/ADR-017-public-site.md) (Decision → Language auto-pick).
- **English meeting mock** (built): the hero's standup quote is in English on the English site, Danish on the Danish.
- **Standout features** (waiting for a pick): voice control, AI-native, speed and EU hosting are spread over the
  page today, and voice control is not on it at all. Three directions in
  [prototypes/site-pillars/](../prototypes/site-pillars/index.html). Each one leads with voice, the core product
  ([task 048](048-voice-understanding.md)).

## Progress

- [x] Language auto-pick: `site/nginx.conf`, `site/lang-pick.conf`, `site/integrations/lang.mjs` (the English → Danish
      map, from the built hreflang links), the switch's `?lang=`, and the `kupro_lang` cookie on both cookies pages.
      Checked against the built image: 15 request cases with curl, and the switch flow in Chromium with a `da-DK`
      locale.
- [x] English meeting mock: `site/src/i18n/en.ts`, `site/src/components/Landing.astro`.
- [x] Owner leans to 02 hero switcher (2026-12-09); three takes on it added: 02a side rail, 02b live board,
      02c rotating headline.
- [ ] Owner picks one of 02, 02a, 02b, 02c and it is recorded here.
- [ ] Build the pick in `site/` in both languages. Update ADR-017's story order, since the landing page then leads
      with voice rather than only the meeting agent.

## Standout features: what each direction shows

| Pillar | Proof point on the page |
|---|---|
| Voice control | Push to talk (Ctrl+Space or the mic): change, navigate, dictate; plus the meeting agent. Danish and English |
| AI-native | Web, CLI and MCP in parity; agents connect in two commands; every change says who made it and how |
| Fast | < 500 ms for 99 of 100 actions at the server ([ADR-010](../docs/adr/ADR-010-performance-budget.md)); no setup |
| EU hosted | OVHcloud and Scaleway in France, built in Denmark, the AI included; nothing trains a model |

Direction 02 needs client JavaScript for the hero (an external file: the CSP allows `script-src 'self'`); 01 and
03 can be built static, with the demos as optional enhancements. Of the 02 takes, 02a degrades best without
JavaScript (the four claims are plain text in the rail); 02b needs the most script (a scripted board).
