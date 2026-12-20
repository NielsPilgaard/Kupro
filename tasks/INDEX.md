---
title: 'Task Index'
description: >-
  All task specs with priority, phase, dependencies and status, in recommended build order. Pick the first Todo row
  whose dependencies are Done.
status: 'Active'
purpose: 'Lookup table from task number to priority and build order; the only place task priority is recorded.'
---

# Task Index

## TL;DR

P0 = foundation, blocks everything. P1 = v1 must-have, backs a product principle ([product.md](../docs/product.md)).
P2 = v1 scope, but can ship last. P3 = after v1. Work rows top to bottom; status lives in each task's frontmatter.

## Priority

| Priority | Meaning |
|---|---|
| P0 | Critical path — nothing else can start without it |
| P1 | v1 must-have: agent parity, speed, delivery plan, meeting agent, running in prod |
| P2 | v1 scope, not on the critical path |
| P3 | After v1 — start only when v1 is in prod |

## Open tasks (build order)

| # | Task | Priority | Phase | Depends on | Status |
|---|---|---|---|---|---|
| 3 | [013 Production deploy on OVHcloud + Dokploy](013-deploy.md) | P1 | 0 | 001, 002 | Todo |
| 4 | [039 Safe delivery: merge gate, full parallel E2E, automatic rollback](039-safe-delivery.md) | P1 | 0 | 001 (013 to close) | In progress |
| 15 | [015 Meeting agent — AI in the room](015-meeting-agent.md) | P1 | 2 | 004, 006, 010, 012 | In progress |
| 20 | [020 CLI install script and `kupro install mcp`](020-cli-distribution.md) | P1 | 1 | 005, 006 (013 to close) | In progress |
| 22 | [022 Open-source readiness](022-open-source-readiness.md) | P1 | 1 | — | In progress |
| 23 | [023 Import framework, CSV and snapshot import](023-import-framework.md) | P1 | 1 | 016 (013 to close) | In progress |
| 25 | [025 Import from Azure DevOps (Services and Server)](025-import-azure-devops.md) | P1 | 1 | 023 | In progress |
| 55 | [055 Import Epics as projects](055-import-epics-as-projects.md) | P1 | 1 | 023, 025 | Built; one live run left (manual step) |
| 61 | [061 Findings from the Azure DevOps import test run](061-import-test-run-findings.md) | P1 | 1 | 023, 025, 055 | In progress |
| 26 | [026 Import from Linear and Trello](026-import-linear-trello.md) | P2 | 1 | 023 | In progress |
| 27 | [027 Import from GitHub Issues, Monday and YouTrack](027-import-github-monday-youtrack.md) | P2 | 1 | 023 | In progress |
| 35 | [035 Workspace AI connections (bring your own key)](035-ai-connections.md) | P1 | 2 | 015, 017, 018 | In progress |
| 36 | [036 Voice control](036-voice-control.md) | P1 | 2 | 035 | In progress |
| 48 | [048 Voice understanding: semantic reading, measured on a Danish and English corpus](048-voice-understanding.md) | P1 | 2 | 036 | In progress |
| 59 | [059 Voice reports: send a failed push-to-talk recording to Kupro, with consent](059-voice-reports.md) | P1 | 2 | 036, 048, 040 | In progress: built, legal review passed; waits for PR #120 and turning it on |
| 69 | [069 Voice results in a centred dialog instead of the bottom sheet](069-voice-centred-dialog.md) | P1 | 2 | 036, 059 | Todo: prototype first |
| 38 | [038 On-device transcription (proposal)](038-on-device-transcription.md) | P3 | 2 | 036 | Proposed: waits for a customer ask |
| 43 | [043 Ask for more AI hours during the beta](043-ai-hours-request.md) | P1 | 1 | 017, 040 | In progress |
| 47 | [047 Feedback widget: screenshot bug reports that land as issues](047-feedback-widget.md) | P1 | 1 | 040 | In progress |
| 65 | [065 Roadmap mode for the delivery plan](065-plan-roadmap-mode.md) | P1 | 1 | 011 | Todo: prototypes first |
| 63 | [063 What is still open for a milestone](063-milestone-health.md) | P1 | 1 | 009, 011 | Todo |
| 66 | [066 Table mode for the issue list](066-list-table-mode.md) | P1 | 1 | 004, 007 | Todo: prototypes first |
| 72 | [072 Filter and sort the project list and board](072-list-board-filters.md) | P1 | 1 | 007, 009 | Todo: prototypes first |
| 73 | [073 My issues that are readable on wide screens and phones](073-my-issues-layout.md) | P1 | 1 | 007 | Todo: prototypes first |
| 50 | [050 Public site polish: language auto-pick, English meeting mock, standout features](050-site-polish.md) | P1 | 1 | — | In progress |
| 53 | [053 Public site story: one promise, a features page, a founder note](053-site-story.md) | P1 | 1 | 050 | In progress |
| 49 | [049 Styled emails with short links](049-email-design.md) | P2 | 2 | 044 | Todo |
| 51 | [051 Scoped API tokens for agents](051-token-scopes.md) | P2 | 1 | 002, 006 | Todo: thin draft, grill before building |
| 52 | [052 Fallback AI providers (Corti, TensorX, Hetzner GPUs)](052-ai-fallback.md) | P2 | 2 | 035, 048 | Parked until model flakiness becomes a larger problem. TensorX checked; its eval needs a key in `notes/tensorx.env` |
| 54 | [054 Ask Kupro: answers to questions about Kupro, typed or spoken](054-ask-kupro.md) | P2 | 2 | 036, 048 | Todo: draft, grill before building |
| 56 | [056 Voice parity: say anything you can click](056-voice-parity.md) | P1 | 2 | 036, 048, 057 | Todo: draft, grill before building |
| 58 | [058 Project hour budget](058-project-hour-budget.md) | P2 | 1 | 011, 034 | In progress |
| 60 | [060 Delete an issue](060-delete-issue.md) | P2 | 1 | 004, 010, 034 | Todo |
| 67 | [067 Delete a project](067-delete-project.md) | P2 | 1 | 003, 060 | Todo: decide D1 to D4 first |
| 70 | [070 One sprint across projects, with a project filter](070-sprints-across-projects.md) | P2 | 1 | 010, 028 | Todo: decide D1, then prototypes |
| 71 | [071 Acceptance criteria on an issue](071-acceptance-criteria.md) | P2 | 1 | 004, 025 | Todo: decide D1 to D3 first |
| 62 | [062 The plan counts remaining work](062-plan-remaining-work.md) | P2 | 1 | 011, 058 | Todo: decide D1 and D2 first |
| 64 | [064 Export the current list or plan as CSV](064-export-view-csv.md) | P2 | 1 | 009, 011, 016, 066 | Todo: decide D1 first |
| 32 | [032 PgBouncer in Aspire and the compose stack](032-pgbouncer.md) | P3 | 1 | 013 | Todo |
| 41 | [041 Trial lifecycle and free-access end](041-trial-lifecycle.md) | P3 | 1 | 040 | Todo |

## What an agent can pick up

Checked 2026-12-08. The build order above is not the same as what is buildable. **Pick up next**: 048 (voice
understanding: D10 new-issue form, D8 renaming (057), D7 pages, D9 new sprint, §5 near-miss suggestions and the model comparison built; what is left waits on recordings and the owner; corpus, eval, reader, OfflineFirst, the gap metric and
panel and the 3 s voice timeout are built, see its Progress). In parallel: 047's build
(parts 1 to 6 built: keys, the direct intake, the Owners' copy, the widget package and Settings → Feedback as prototype 07 with the one-line install; part 5, Kupro's own button (§5), is built and off; part 6, status emails (§3); next dictation, see its Progress). 060 (delete an issue) is recommended before 047's button is turned on, since widget reports are kept until their issue is deleted; 049's prototypes; 066 and 065 prototypes, 063 and 064 (spreadsheet planners). From QA on 2026-12-18: 068 and 061's Q1 and Q2 are built (one PR); next the prototypes for 069, 072 and 073; 067, 070 and 071 wait on the owner's decisions. 039 part D is built; its setup and drill need 013 live.
050 is built (prototype 02b on the landing page) and waits for the owner's review of PR #90. 053 is built (landing page C3,
Features page B4, founder note) and waits for the owner's review of PR #105. 056 (voice parity) comes
now that 048's D7 and D9 are built; its open questions need grilling first. 059 is built and its legal review passed; it waits on the owner (PR #120 review, then turning it on). Every other open row waits on a person.
Steps only a person can do are in [manual-steps.md](manual-steps.md). Don't spend a session re-deriving this; read this table, and update it when a step is done. "Depends on" lists what
blocks *starting*; a dependency that only blocks closing a task is written "(N to close)".

| Task | State | What unblocks an agent |
|---|---|---|
| 013 | Code is in the repo, and so is the go-live kit (`scripts/go-live/`), which scripts the setup. VPS, Dokploy and GitHub are set up; the first deploy went live on 2026-12-09, ahead of the EU contract by the owner's choice. Left: go-live steps from 6 on in [manual-steps](manual-steps.md) | The owner: Keycloak admin (step 6) and the rest of go-live |
| 015 | Built; the accuracy check and real-meeting trial are manual steps | Recorded standups |
| 022 | Only manual steps left: the CLA test from a second account and the changelog workflow's Claude token; the README check on GitHub. The demo seed ran clean against a local stack on 2026-12-08 (after a CLI path fix) | The owner for the first two; any agent once the README is on `main` |
| 020 | Code is in the repo and 0.1.0 is released, unsigned. Windows signing through Azure Artifact Signing is built but dormant until the owner buys the account; Windows blocked 0.1.0 on one PC | The checks on real PCs and, later, the signing account (manual steps) |
| 023 | Built, web wizard and Hierarchy trees included. Left: three official product marks (manual) and the production run | The owner for the marks; 013 Done for the run |
| 055 | Built (2026-12-14): the Projects step, CLI, plan and report. Left: one live run against a real organisation, checked by its owner | The owner (manual steps) |
| 061 | The 2026-12-16 test run: the dry-run crash (F1) and stepper ticks (F2) fixed. QA (2026-12-18) confirmed people import (V1) and added Q1 to Q3 (§4). Left: verify V2 to V4 on the next live run, then build B1 to B7 and Q3 (B3 needs a prototype, B4 a decision, Q3 a repro on the real plan); Q1 and Q2 built | The owner's live run for §2; any agent for §3 |
| 025, 026 | Connectors, default mappings, `--local`, wizard extras, Trello's authorize link and all four site pages done. Jira Cloud is recorded and replayed (`RecordedHttp`, the pattern for the rest). Left: the other recordings and the close (sandbox accounts, manual steps) | The sandboxes |
| 027 | GitHub (with Projects (v2) boards), YouTrack and Monday done, site pages included. Left: the recorded fixtures and live runs | The GitHub, YouTrack and Monday sandboxes (manual steps) |
| 039 | ADR-023 accepted; parts A to D built: sharded parallel E2E, a test for every flow, migration lint, N-1 job, CD's smoke, bake, promote, rollback, revert PR and alert. Left: the smoke workspace, the drill, the internal flag | 013 live for the secrets and the drill (auto-merge is on since 2026-12-07) |
| 058 | API, CLI, MCP, web (prototype 01, in the plan), tests and docs built. Left: the import of a Kupro export keeps the budget (`KuproExportConnector`, `SnapshotModel`, `ImportCommit`) | Nothing |
| 032 | P3, and starts only on a production measure | v1 in prod and a trigger from the task |
| 035 | ADR-022 accepted; everything built and tested, the key-leak tests included | A second Scaleway account (manual step) for the end-to-end try; the legal review |
| 036 | API, voice-button preference, `kupro say`, the web (both button styles, card, dictation) and what was said on activity entries built; the 360 px and keyboard Playwright runs pass | A Scaleway key for the 3 s measurement |
| 041 | Spec moved out of 040 on 2026-11-30 | Starts when paid plans have a date (ADR-013 OQ-5) |
| 043 | Built to the pick (tester 01, operator 03, usage 03): API, CLI, MCP, web, tests, deploy setting, and the E2E flow on the beta stack. Left: the privacy wording | The owner's legal review (manual step E2) |
| 048 | Corpus (755 cases), offline eval in CI, semantic reader, OfflineFirst (model only when unsure), the gap panel, the 3 s voice timeout, `scripts/voice-eval.ps1`, D7–D10 and §5 (near-miss suggestions) built; OfflineFirst 100 % on the 132-case sample (2026-12-15); model comparison done 2026-12-18, the default stays | The transcription hint waits on the recordings. Capturing real commands waits on the owner (privacy). The eval key is in `notes/voice-eval.env`; the recordings are a manual step |
| 047 | Parts 1 and 2 built 2026-12-18: feedback keys (REST, CLI), the anonymous intake that files a report as an issue, the Owners' raw copy, and the widget package (`packages/feedback/`). Parts 3 and 4 (2026-12-19): Settings → Feedback as prototype 07, the one-line install (`/feedback/embed.js`), live check and hand-off page. Part 5 (2026-12-20): Kupro's own button, off until `FEEDBACK_KEY` is set. Part 6 (2026-12-20): status emails to the reporter, and a retry files a report once | Any agent: dictation (the widget's mic button), then a closing comment marked for the reporter (prototype first). Reports have no deadline (D6), so [060](060-delete-issue.md) is recommended before the button is on. Owner: turn it on ([manual step](manual-steps.md#by-task)) |
| 059 | Built to prototype 01 (API, CLI, MCP, web, tests, docs); legal review passed 2026-12-15, wording on the privacy page; PR #120 | The owner's review of PR #120, then the manual step (tell Owners, turn it on); off until then |
| 060 | Spec written, D1 to D9 decided (owner, 2026-12-14). No prototypes needed | Nothing |
| 067, 070, 071 | Drafts from QA on 2026-12-18, each with proposals for its open questions | The owner's decisions |
| 069 | Owner decided a centred dialog (2026-12-18); one prototype to confirm size | Any agent for the prototype; the owner's pick |
| 072, 073 | Specs written (QA, 2026-12-18); 073 has four directions and a recommendation | Any agent for the prototypes; the owner's pick |
| 050 | Language auto-pick, the English meeting mock and the standout-features hero (prototype 02b) built | The owner's review of PR #90 |
| 066, 065 | Specs written 2026-12-16 | Any agent: the prototypes (`prototypes/list-table/`, `prototypes/plan-roadmap/`); then the owner's pick |
| 063 | Spec written 2026-12-16; no prototypes needed | Nothing |
| 062 | Spec written 2026-12-16 | The owner's answers to D1 and D2 |
| 064 | Spec written 2026-12-16 | The owner's answer to D1; the list export waits for 066's roll-ups |

## Completed

| Task | Phase | Status |
|---|---|---|
| [000 Frontend ideas, branding and design guide](completed/000-frontend-ideas.md) | 0 | Done |
| [001 Repo scaffold, dev environment, CI](completed/001-repo-scaffold.md) | 0 | Done |
| [002 Authentication and API tokens](completed/002-auth.md) | 0 | Done |
| [003 Workspaces, projects, members](completed/003-workspaces-projects.md) | 1 | Done |
| [004 Issues core](completed/004-issues-core.md) | 1 | Done |
| [005 CLI](completed/005-cli.md) | 1 | Done |
| [006 MCP server](completed/006-mcp.md) | 1 | Done |
| [014 Performance budget enforcement](completed/014-perf-budget.md) | 1 | Done |
| [007 Web UI — list, board, issue detail, command palette](completed/007-web-core-ui.md) | 1 | Done |
| [010 Sprints](completed/010-sprints.md) | 1 | Done |
| [011 Delivery plan view v1](completed/011-delivery-plan.md) | 1 | Done |
| [009 Search](completed/009-search.md) | 1 | Done |
| [008 Comments, attachments, activity feed](completed/008-comments-attachments.md) | 1 | Done |
| [012 Realtime updates](completed/012-realtime.md) | 1 | Done |
| [057 Rename an issue by voice, in a command and in a meeting](completed/057-rename-by-voice.md) | 2 | Done |
| [016 Workspace export](completed/016-workspace-export.md) | 1 | Done |
| [018 Members page and billing access](completed/018-members-billing-access.md) | 1 | Done |
| [021 Backup and restore rehearsal (local)](completed/021-backup-rehearsal.md) | 0 | Done |
| [017 Meeting agent AI budget](completed/017-meeting-agent-budget.md) | 2 | Done |
| [019 Public website](completed/019-public-site.md) | 1 | Done |
| [028 Sprint close review, split carry-over and burndown](completed/028-sprint-close-burndown.md) | 1 | Done |
| [029 Speed, first batch](completed/029-speed-first-batch.md) | 1 | Done |
| [031 Agent token budget](completed/031-agent-token-budget.md) | 1 | Done |
| [030 In-memory plan cache with FusionCache](completed/030-plan-cache.md) | 1 | Done |
| [033 Pick the import UI direction](completed/033-import-ui-direction.md) | 1 | Done |
| [040 Private beta, waitlist and the operator backoffice](completed/040-launch-access.md) | 1 | Done |
| [037 First-run onboarding](completed/037-onboarding.md) | 2 | Done |
| [042 Phone navigation](completed/042-phone-navigation.md) | 2 | Done |
| [044 Outbox](completed/044-outbox.md) | 1 | Done |
| [024 Import from Jira (Cloud and Data Center)](completed/024-import-jira.md) | 1 | Done |
| [034 Time registration](completed/034-time-registration.md) | 2 | Done |
| [045 Review fixes: relations, settings shell, sprint dates](completed/045-review-fixes.md) | 1 | Done |
| [046 Readability and structure: text size, issue panel, new issue, admin navigation](completed/046-ui-review-prototypes.md) | 1 | Done |

## Rationale

- **013 early**: deploying right after auth catches hosting/backup problems while the app is small ([ADR-004](../docs/adr/ADR-004-hosting.md)).
- **005, 006 before UI**: agent parity is principle #1 ([ADR-001](../docs/adr/ADR-001-agent-parity.md)); the CI parity test in 006 guards every later task.
- **014 before UI**: budget enforced from the first endpoints, not retrofitted ([ADR-010](../docs/adr/ADR-010-performance-budget.md)).
- **010 is P1** only because 011 (the differentiator) depends on it.
- **015 is P1**: the meeting agent leads the public site ([ADR-017](../docs/adr/ADR-017-public-site.md)) and 017 depends on it.
- **035, 036 are P1** ([ADR-022](../docs/adr/ADR-022-ai-providers-byok.md)): a workspace's own key gives unlimited
  voice, and voice control lowers friction for people who find typing or spelling hard, or work in the field.
- **Import is P1** ([ADR-019](../docs/adr/ADR-019-import.md)): teams with history in another tool don't switch
  without it. 023 is built ahead of 013, but closes only after one run against production storage and jobs; Jira and Azure DevOps
  (024, 025) are the largest switcher pools. Linear, Trello and the rest (026, 027) are P2.
- **055 is P1**: teams with one Azure DevOps project and an Epic per product can't get a useful first import without it.
- **040 is P1**: hosted Kupro launches as a free private beta ([ADR-013](../docs/adr/ADR-013-seats-billing.md)), so
  the waitlist, invites and the workspace-creation gate must exist before the first external user.
- **043 is P1**: beta testers who run out of AI hours need a way to tell us, and their requests and usage are what
  the price is set from ([ADR-013](../docs/adr/ADR-013-seats-billing.md) "More hours on request").
- **047 is P1**: beta testers and Skoleoverblikket's starter schools need a two-click way to report bugs with the
  context attached, or the reports don't come. One widget serves both.
- **048 is P1**: voice is the core product; a clear command that does nothing loses the person. Understanding is
  measured on a Danish and English corpus, with real model runs.
- **063, 065, 066 are P1**: leads who plan in spreadsheets only give the sheet up when Kupro gives the same overview
  and control: a sheet-like table, a roadmap for stakeholders, and "what's open for the next milestone". The delivery
  plan is the differentiator, and these make it usable for them. 062 and 064 are P2: useful, but the sheet can be
  dropped without them.
- **041 is P3**: trials only matter once there is something to subscribe to; it starts with paid plans.
- **P2 tasks** are independent of each other and can run in parallel once their dependencies are Done.

When adding a task: give it a row here with a priority, and move the row to Completed when its status becomes Done.
