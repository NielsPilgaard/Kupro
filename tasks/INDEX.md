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
| 15 | [015 Meeting agent — AI in the room](015-meeting-agent.md) | P1 | 2 | 004, 006, 010, 012 | In progress |
| 20 | [020 CLI install script and `kupro install mcp`](020-cli-distribution.md) | P1 | 1 | 005, 006 | In progress |
| 23 | [023 Import framework, CSV and snapshot import](023-import-framework.md) | P1 | 1 | 016 | In progress |
| 25 | [025 Import from Azure DevOps (Services and Server)](025-import-azure-devops.md) | P1 | 1 | 023 | In progress |
| 61 | [061 Findings from the Azure DevOps import test run](061-import-test-run-findings.md) | P1 | 1 | 023, 025, 055 | In progress |
| 26 | [026 Import from Linear and Trello](026-import-linear-trello.md) | P2 | 1 | 023 | In progress |
| 27 | [027 Import from GitHub Issues, Monday and YouTrack](027-import-github-monday-youtrack.md) | P2 | 1 | 023 | In progress |
| 35 | [035 Workspace AI connections (bring your own key)](035-ai-connections.md) | P1 | 2 | 015, 017, 018 | In progress |
| 48 | [048 Voice understanding: semantic reading, measured on a Danish and English corpus](048-voice-understanding.md) | P1 | 2 | 036 | In progress |
| 69 | [069 Voice results in a centred dialog instead of the bottom sheet](069-voice-centred-dialog.md) | P1 | 2 | 036, 059 | Todo: prototype first |
| 38 | [038 On-device transcription (proposal)](038-on-device-transcription.md) | P3 | 2 | 036 | Proposed: waits for a customer ask |
| 47 | [047 Feedback widget: screenshot bug reports that land as issues](047-feedback-widget.md) | P1 | 1 | 040 | In progress |
| 79 | [079 Feedback notifications: hear about new reports](079-feedback-notifications.md) | P1 | 1 | 047 | In progress |
| 80 | [080 Persona pages: one landing page per kind of customer](080-persona-pages.md) | P2 | 1 | 053 | In progress |
| 65 | [065 Roadmap mode for the delivery plan](065-plan-roadmap-mode.md) | P1 | 1 | 011 | Todo: prototypes first |
| 66 | [066 Table mode for the issue list](066-list-table-mode.md) | P1 | 1 | 004, 007 | Todo: prototypes first |
| 72 | [072 Filter and sort the project list and board](072-list-board-filters.md) | P1 | 1 | 007, 009 | Todo: prototypes first |
| 73 | [073 My issues that are readable on wide screens and phones](073-my-issues-layout.md) | P1 | 1 | 007 | Todo: prototypes first |
| 91 | [091 Specs an agent can review, with decisions on record](091-reviewable-specs.md) | P1 | 1 | 004, 006, 008, 020, 076 (part 4) | In progress: versions, decisions and reviews built; web part next |
| 49 | [049 Styled emails with short links](049-email-design.md) | P2 | 2 | 044 | Todo |
| 81 | [081 Deploys without downtime](081-no-downtime-deploys.md) | P2 | 1 | 039 | Todo: shallow draft, settle its open questions first |
| 51 | [051 Scoped API tokens for agents](051-token-scopes.md) | P2 | 1 | 002, 006 | Todo: thin draft, grill before building |
| 52 | [052 Fallback AI providers (Corti, TensorX, Hetzner GPUs)](052-ai-fallback.md) | P2 | 2 | 035, 048 | Parked until model flakiness becomes a larger problem. TensorX checked; its eval needs a key in `notes/tensorx.env` |
| 54 | [054 Ask Kupro: answers to questions about Kupro, typed or spoken](054-ask-kupro.md) | P2 | 2 | 036, 048 | Todo: draft, grill before building |
| 56 | [056 Voice parity: say anything you can click](056-voice-parity.md) | P1 | 2 | 036, 048, 057 | Todo: draft, grill before building |
| 67 | [067 Delete a project](067-delete-project.md) | P2 | 1 | 003, 060 | Todo: decide D1 to D4 first |
| 70 | [070 One sprint across projects, with a project filter](070-sprints-across-projects.md) | P2 | 1 | 010, 028 | Todo: decide D1, then prototypes |
| 71 | [071 Acceptance criteria on an issue](071-acceptance-criteria.md) | P2 | 1 | 004, 025 | Todo: decide D1 to D3 first |
| 62 | [062 The plan counts remaining work](062-plan-remaining-work.md) | P2 | 1 | 011, 058, 085 | Todo: decide D1 and D2 first |
| 64 | [064 Export the current list or plan as CSV](064-export-view-csv.md) | P2 | 1 | 009, 011, 016, 066 | Todo: decide D1 first |
| 75 | [075 Outbound webhooks](075-webhooks.md) | P2 | 1 | 012, 044 | Todo: decide D1 to D4 first |
| 76 | [076 GitHub integration: issue keys in branches, commits and pull requests](076-github-integration.md) | P2 | 1 | 004, 008, 044 | Todo |
| 77 | [077 GitLab integration (gitlab.com and self-managed)](077-gitlab-integration.md) | P2 | 1 | 076 | Todo: after 076 |
| 74 | [074 Signed Windows CLI releases](074-cli-signing.md) | P3 | 1 | 020 | Todo: waits on buying the signing account |
| 32 | [032 PgBouncer in Aspire and the compose stack](032-pgbouncer.md) | P3 | 1 | 013 | Todo |
| 78 | [078 Helpdesk integrations: Herodesk, then Zendesk](078-helpdesk-integrations.md) | P3 | 1 | 047, 075 | Todo: decide D1 to D3; contact Herodesk |
| 89 | [089 One module per import source](089-import-source-module.md) | P3 | 1 | 023, 084 | Todo: start with the next new import source |
| 90 | [090 One batch writer for the import](090-import-batch-writer.md) | P3 | 1 | 023 | Todo: start when ImportCommit needs other work |
| 93 | [093 EF rules as attributes on the entity](093-ef-attributes.md) | P3 | 1 | 091 | Todo |
| 41 | [041 Trial lifecycle and free-access end](041-trial-lifecycle.md) | P3 | 1 | 040 | Todo |

## What an agent can pick up

Checked 2026-12-31. The build order above is not the same as what is buildable. 036, 060 (delete an issue), 063 (what is open for a milestone), 082 (heard speech becomes a change in one place), 083 (one module for a metered AI call), 084 (dated versions become milestones), 085 (one rule for which work counts), 058 (project hour budget), 086 (old keys everywhere), 087 (one place decides what a change refreshes), 088 (one way to grant AI hours) and 092 (search in large workspaces) are done. **Pick up next**: 091's web prototypes (section 6: decisions, findings and the diff in the issue); 023's production run once its proxy fix is deployed and the owner has picked the workspace; 048 (voice
understanding: D10 new-issue form, D8 renaming (057), D7 pages, D9 new sprint, §5 near-miss suggestions and the model comparison built; what is left waits on recordings and the owner; corpus, eval, reader, OfflineFirst, the gap metric and
panel and the 3 s voice timeout are built, see its Progress). In parallel: 047's build
(parts 1 to 7 built: keys, the direct intake, the Owners' copy, the widget package, Settings → Feedback as prototype 07 with the one-line install, Kupro's own button (§5, off) and status emails (§3); next dictation, see its Progress). 049's prototypes; 066 and 065 prototypes, and 064 (spreadsheet planners). From QA on 2026-12-18: 068 and 061's Q1 and Q2 are built (PR #133); next the prototypes for 069, 072 and 073; 067, 070 and 071 wait on the owner's decisions.
056 (voice parity) comes now that 048's D7 and D9 are built; its open questions need grilling first. Every other open
row waits on a person. On 2026-12-20 the owner closed 013, 022, 039, 043, 055 and 059, whose only open items were manual.
Steps only a person can do are in [manual-steps.md](manual-steps.md). Don't spend a session re-deriving this; read this table, and update it when a step is done. "Depends on" lists what
blocks *starting*; a dependency that only blocks closing a task is written "(N to close)".

| Task | State | What unblocks an agent |
|---|---|---|
| 015 | Built; the accuracy check and real-meeting trial are manual steps | Recorded standups |
| 020 | Code is in the repo, 0.1.0 is released and the production realm has the CLI's client. Signing moved to [074](074-cli-signing.md) (2026-12-20). Left: the acceptance checks (`install mcp --remote` against production, idempotent install, `kupro update`, a half-failed upload, the skill test) and the clean-machine checks | Any agent for the checks it can run; the owner for the clean Windows, macOS and Linux machines (manual step) |
| 023 | Built, web wizard and Hierarchy trees included; source cards keep plain names (no official marks, owner 2026-12-20). The 1,000-row CSV check is done through web and CLI, and the 10,500-item run is rehearsed on the E2E stack (2026-12-31), which fixed uploads over 2 MB. Left: that run on production, steps in the task | The proxy fix deployed, and the owner's choice of workspace and restart time (the run itself is allowed, 2026-12-20) |
| 061 | The 2026-12-16 test run (055's live run with a real organisation is done, 2026-12-20; V2 to V4 not yet confirmed): the dry-run crash (F1) and stepper ticks (F2) fixed. QA (2026-12-18) confirmed people import (V1) and added Q1 to Q3 (§4). B1, B2, B4, B5 and B6 built (unread items reported, hidden and unused types, deleting an import, dry-run progress, footer tone). Left: verify V2 to V4 on the next live run; B3 (prototype first), cleaning up uploads left by imports ended before B4, B7 (with the owner), Q3 (a repro on the real plan) and the PR #142 review's three open points (§3); Q1 and Q2 built | The owner's live run for §2; any agent for §3 |
| 025, 026 | Connectors, default mappings, `--local`, wizard extras, Trello's authorize link and all four site pages done. Jira Cloud is recorded and replayed (`RecordedHttp`, the pattern for the rest). Left: the other recordings and the close (sandbox accounts, manual steps) | The sandboxes |
| 027 | GitHub (with Projects (v2) boards), YouTrack and Monday done, site pages included. Left: the recorded fixtures and live runs | The GitHub, YouTrack and Monday sandboxes (manual steps) |
| 032 | P3, and starts only on a production measure | v1 in prod and a trigger from the task |
| 035 | ADR-022 accepted; everything built and tested, the key-leak tests included; legal review done (2026-12-20) | A second Scaleway account (manual step) for the end-to-end try |
| 041 | Spec moved out of 040 on 2026-11-30 | Starts when paid plans have a date (ADR-013 OQ-5) |
| 048 | Corpus (755 cases), offline eval in CI, semantic reader, OfflineFirst (model only when unsure), the gap panel, the 3 s voice timeout, `scripts/voice-eval.ps1`, D7–D10 and §5 (near-miss suggestions) built; OfflineFirst 100 % on the 132-case sample (2026-12-15); model comparison done 2026-12-18, the default stays | The transcription hint waits on the recordings. Capturing real commands waits on the owner (privacy). The eval key is in `notes/voice-eval.env`; the recordings are a manual step |
| 047 | Parts 1 and 2 built 2026-12-18: feedback keys (REST, CLI), the anonymous intake that files a report as an issue, the Owners' raw copy, and the widget package (`packages/feedback/`). Parts 3 and 4 (2026-12-19): Settings → Feedback as prototype 07, the one-line install (`/feedback/embed.js`), live check and hand-off page. Part 5 (2026-12-20): Kupro's own button, off until `FEEDBACK_KEY` is set. Part 6 (2026-12-20): status emails to the reporter, and a retry files a report once | Any agent: dictation (the widget's mic button), then a closing comment marked for the reporter (prototype first). Reports have no deadline (D6); one goes when its issue is deleted ([060](completed/060-delete-issue.md)). Owner: turn it on ([manual step](manual-steps.md#by-task)) |
| 079 | Built 2026-12-22 (API, CLI, web, tests). Left: the privacy text, in 047's manual step for turning the button on | Nothing: the owner's manual step |
| 080 | Five persona pages and the default page's "Who is it for?" row built in `site/` from the accepted prototype (2026-12-22). Left: OG image per persona, link check, Lighthouse | Nothing |
| 049 | A plain HTML part with links behind buttons and link text ships with every email (2026-12-24). Left: the designed layout and the operator preview | Prototypes, then the owner's pick |
| 081 | Shallow draft (2026-12-24) | Nothing for the measurement (question 1); the owner's decisions for the rest |
| 067, 070, 071 | Drafts from QA on 2026-12-18, each with proposals for its open questions | The owner's decisions |
| 069 | Owner decided a centred dialog (2026-12-18); one prototype to confirm size | Any agent for the prototype; the owner's pick |
| 072, 073 | Specs written (QA, 2026-12-18); 073 has four directions and a recommendation | Any agent for the prototypes; the owner's pick |
| 066, 065 | Specs written 2026-12-16 | Any agent: the prototypes (`prototypes/list-table/`, `prototypes/plan-roadmap/`); then the owner's pick |
| 062 | Spec written 2026-12-16 | The owner's answers to D1 and D2 |
| 093 | Spec written 2026-12-30; `Decision.cs` shows the pattern | Nothing |
| 091 | Parts 1 to 3 of 4, description versions, decisions and reviews (API, CLI, MCP, skill), built 2026-12-30 | The web part needs prototypes and the owner's pick; the review runs by hand need Codex installed; part 4 waits on 076 |
| 089, 090 | Specs written 2026-12-26 | 089: the next new import source. 090: other work in `ImportCommit` |
| 064 | Spec written 2026-12-16 | The owner's answer to D1; the list export waits for 066's roll-ups |
| 075, 078 | Drafts written 2026-12-22 (integrations), each with proposals for its open questions | The owner's decisions; for 078 also the answer from Herodesk about its API |
| 076 | D1 to D4 decided 2026-12-29 | Nothing for the build, on GitHub's documented sample payloads; the live run waits on the GitHub App (manual step) |
| 077 | D1 and D2 decided 2026-12-29 | 076 |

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
| [013 Production deploy on OVHcloud + Dokploy](completed/013-deploy.md) | 0 | Done |
| [022 Open-source readiness](completed/022-open-source-readiness.md) | 1 | Done |
| [039 Safe delivery: merge gate, full parallel E2E, automatic rollback](completed/039-safe-delivery.md) | 0 | Done |
| [043 Ask for more AI hours during the beta](completed/043-ai-hours-request.md) | 1 | Done |
| [055 Import Epics as projects](completed/055-import-epics-as-projects.md) | 1 | Done |
| [059 Voice reports: send a failed push-to-talk recording to Kupro, with consent](completed/059-voice-reports.md) | 2 | Done |
| [046 Readability and structure: text size, issue panel, new issue, admin navigation](completed/046-ui-review-prototypes.md) | 1 | Done |
| [050 Public site polish: language auto-pick, English meeting mock, standout features](completed/050-site-polish.md) | 1 | Done |
| [053 Public site story: one promise, a features page, a founder note](completed/053-site-story.md) | 1 | Done |
| [068 QA fixes: close the issue panel from outside, full label names](completed/068-qa-small-fixes.md) | 1 | Done |
| [036 Voice control](completed/036-voice-control.md) | 2 | Done |
| [060 Delete an issue](completed/060-delete-issue.md) | 1 | Done |
| [063 What is still open for a milestone](completed/063-milestone-health.md) | 1 | Done |
| [082 One module turns heard speech into a proposed change](completed/082-heard-change.md) | 2 | Done |
| [083 One module for a metered AI call](completed/083-metered-ai-call.md) | 2 | Done |
| [084 Imported versions with a date become milestones by default](completed/084-import-dated-versions.md) | 1 | Done |
| [085 One rule for which work counts](completed/085-counting-effort.md) | 1 | Done |
| [086 An imported issue answers to its old key everywhere](completed/086-old-keys-everywhere.md) | 1 | Done |
| [087 One place decides what a change refreshes in the web app](completed/087-web-cache-changes.md) | 1 | Done |
| [088 One way to grant AI hours](completed/088-ai-hours-grant.md) | 1 | Done |
| [058 Project hour budget](completed/058-project-hour-budget.md) | 1 | Done |
| [092 Fast search in large workspaces again](completed/092-search-large-workspaces.md) | 1 | Done |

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
- **091 is P1**: teams that build with AI put most of the work into the task, so a spec has to be reviewable by their
  agents and its decisions have to be trusted. Its first part also fixes two writers silently overwriting a description.
- **075 to 077 are P2**: the Git integration is in [product.md](../docs/product.md)'s Integrations, and webhooks are
  the layer it and the helpdesks build on (075 D1 moves them into v1). **078 is P3**: helpdesks extend 047's loop,
  but no v1 customer depends on them.
- **082 to 085 are P1**: they fix wrong results in what sets Kupro apart. In order: a meeting that can change the wrong
  issue, a meeting sentence that can be lost, release dates missing from an imported plan, and sprint and plan numbers that
  disagree. **086 to 088 are P2**: something doesn't work or shows late, but there is a way around it. **089 and 090 are
  P3**: they bring users nothing until the code around them changes anyway.
- **041 is P3**: trials only matter once there is something to subscribe to; it starts with paid plans.
- **P2 tasks** are independent of each other and can run in parallel once their dependencies are Done.

When adding a task: give it a row here with a priority, and move the row to Completed when its status becomes Done.
