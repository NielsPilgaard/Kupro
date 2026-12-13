---
title: 'Task 053: Public site story — one promise, a features page, a face'
description: >-
  The landing page sells seven things equally, so none of them stands out. This task gives it one spine ("the tracker
  updates itself": talk and agents do the bookkeeping), adds a Features page with everything Kupro does, and adds a
  short founder note. Copy fixes and the "Coming from…" row are done; the features page, the landing restructure and
  the founder note are prototyped and picked; the Features page is in its second round.
status: 'In progress'
phase: 1
depends_on: ['050']
purpose: 'Implementation spec for task 053.'
---

# Task 053: Public site story

## TL;DR

- **Why**: the hero has four equal tabs and the page has seven sections of value propositions, so no single reason to
  switch stands out. The meta text promised "developers and sales alike", and the page never showed it.
- **Spine**: *the tracker updates itself.* Talk (meeting agent, voice) and agents (MCP, CLI) are two halves of one
  promise: nobody does the bookkeeping. Speed and the EU are reasons to trust it; the delivery plan is the second act.
- **Done (part A)**: headline and copy fixes, and a "Coming from…" row linking the switch pages.
- **Left (parts B–D)**: a Features page, the landing restructure, a founder note. Each is a new screen or major change,
  so it starts as prototypes (AGENTS.md rule 11).
- **How to review**: prototypes live in `prototypes/site-story/` and are published as private artifacts with
  screenshots, so the owner picks without running the stack and normal development isn't blocked.

## Part A — copy (done)

- [x] Headline: "Say it in standup. It's in the tracker." / "Sig det på mødet. Kupro opdaterer opgaverne." Branding
      and vision updated; social cards re-rendered.
- [x] Hero sub-heading carries one idea; meta description drops the unshown "developers and sales" claim.
- [x] Danish: "momsfeltet" in the meeting mock, "Levér ugen", plain quotes in the plan text.
- [x] Fast: "Nothing to configure. Nothing to wait for.", the 0-configuration stat first, 500 ms last.
- [x] Agents: eyebrow "Agents", title "The issue tracker your agents can use too".
- [x] Plan: sub-heading cut to the capacity claim; time registration is its own note (Danish: the Working Time Act).
- [x] Private beta: the hero's secondary call to action is "Switching from Jira?" instead of "See pricing".
- [x] "Coming from another tracker?" row above the price strip, with the seven switch pages and the Jira Data Center
      deadline.
- [x] Product marks on the row and on each switch page, from the app's files (`site/src/marks.ts`), with a "not
      affiliated" line. Shown where the vendor's rules allow it: GitHub ([logo policy](https://docs.github.com/en/site-policy/other-site-policies/github-logo-policy)),
      Linear ([brand](https://linear.app/brand)), YouTrack ([JetBrains brand](https://www.jetbrains.com/company/brand)),
      Monday (press-kit mark, no third-party terms). Jira, Trello and Azure DevOps get a dot in their brand colour instead:
      Atlassian ([trademark guidelines](https://www.atlassian.com/legal/trademark)) and Microsoft
      ([icon terms](https://learn.microsoft.com/en-us/azure/architecture/icons/)) don't allow their logos here, and
      we won't ask. The app's import picker keeps all seven logos.
- [x] The app's stand-in Azure DevOps, Monday and YouTrack marks replaced with the vendors' files.

## Part B — Features page

`/features`, `/da/funktioner`, in the nav and linked with "All features →" at the end of each landing section. Grouped
by job, not by module:

- **Track**: types and hierarchy, the fixed workflow, sprints, list and board, Markdown, relations, search, Ctrl K,
  keyboard, live updates.
- **Plan**: delivery plan, milestones, capacity, time registration.
- **Talk**: meeting agent, voice control, your own AI key.
- **Agents**: REST, CLI, MCP, the two-command install, who-did-what-and-how.
- **Move in and out**: seven imports, CSV, full export, self-hosting (FSL).
- **Trust**: EU vendors, no tracking cookies, no model training, Danish and English.
- **One team**: how sales works in the same tracker with labels and views (vision commitment 2), or leave it out and
  say so here.

Also a Markdown twin and an llms.txt entry, like every page (ADR-017).

- [x] 3 prototypes in [prototypes/site-story/](../prototypes/site-story/index.html): B1 catalogue, B2 chapters, B3
      parity table. The voice column matches the code on 2026-12-13; raising it is [task 056](056-voice-parity.md). Published as a private review
      artifact with screenshots (2026-12-10)
- [x] Owner's pick (2026-12-13): **B2 chapters**, but with more visualisation. Round two is
      [B4 live chapters](../prototypes/site-story/b4-live-chapters.html): the same chapters, each led by something to
      look at or try, and every feature listed under it
- [x] Owner approves B4 (2026-12-13)
- [ ] Built in `site/` in both languages; ADR-017 lists the page

## Part C — landing restructure

Order: hero (one promise) → meeting agent and privacy → agents as the same promise → plan → why trust us (fast, nothing
to configure, EU) → coming from… → price. The hero's four tabs become two or three, or one demo. Update ADR-017's story
order when built.

- [x] 3 prototypes: C1 one demo, C2 two halves ("Nobody updates the tracker. It's up to date anyway."), C3 the
      chores. Same review artifact
- [x] Owner's pick (2026-12-13): **C3 the chores, with C2's headline** "Nobody updates the tracker. It's up to date
      anyway."
- [ ] Danish headline: the owner turned down "ajour" (2026-12-13). Proposed: "Ingen opdaterer opgaverne. De er
      opdateret alligevel." or "Ingen opdaterer trackeren. Den er opdateret alligevel."
- [ ] The headline is the brand tagline: update branding.md, vision.md, the meta and alt texts, and re-render the social
      cards (`bun scripts/brand-images.ts`)
- [ ] "Fixing titles" / "rette titler" and the rename in C3's hero stay (owner, 2026-12-13):
      [task 057](057-rename-by-voice.md) builds renaming, and should be done before this page goes live
- [ ] Capacity in plain words, not the quoted label "needs 4.5, has 3" / "behov 4,5, har 3" (owner, 2026-12-13): "Each
      month shows how many people the work needs and how many you have."
- [ ] The vendor list leaves out Alunta until prices are public
- [ ] Built in `site/` in both languages

## Part D — founder note

One short paragraph with a face and a name near the EU section or on the Features page: who builds Kupro and why.

- [x] Photo: the owner's, in `notes/founder.jpg` (gitignored until the pick)
- [x] Text approved by the owner (2026-12-13), ending "send me an email"; Danish when built. The photo shows only in the
      review artifact; in the repo the prototypes fall back to initials
- [x] Placement: C3's closing letter on the landing page, and the end of the Features page
