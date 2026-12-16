---
title: 'Task 061: Findings from the Azure DevOps import test run (2026-12-16)'
description: >-
  The owner's production test run of an Azure DevOps import found 14 problems. One read bug failed every dry run
  and emptied the plan (people, tasks, sprints, Epics); it is fixed with the stepper ticks. The rest are listed here
  with their cause, to verify after the fix or to build: hidden types, statuses per type, discarding a draft,
  dry-run progress, the footer colour, the wizard's density and a failing item failing the whole run.
status: 'In Progress'
phase: 1
depends_on: ['023', '025', '055']
purpose: 'Checklist of the 2026-12-16 test run: what is fixed, what to verify, what to build.'
---

# Task 061: Findings from the Azure DevOps import test run (2026-12-16)

## TL;DR

- **Why**: the owner imported a real Azure DevOps organisation (one Scrum project) on production. Every dry run failed, and the wizard showed problems that block a first useful import.
- **Root cause of the failure**: Azure DevOps sent a relation without a `url` in a work item's updates, and
  `AdoRelation.Url` was `required`, so one item failed the whole read (Grafana, 6 of 6 runs:
  `JsonException … AdoRelation … missing required properties including: 'url'`). Fixed in §1.
- **What**: §1 is done; §2 lists what to check again on the next live run; §3 lists the work still to do.
- **Not**: the import of other sources; the 055 live run itself (a manual step that now waits on §2).

## 1. Fixed (PR for this task)

- [x] **F1: dry run fails on a link without a URL.** `AdoRelation.Rel`/`Url` are optional; links without a URL are
  skipped, on the item and in its updates. Test: `Links_without_a_url_are_skipped_instead_of_failing_the_read`.
- [x] **F2: going back un-ticks later steps.** The stepper marks every step up to the furthest one reached as done
  (`stepStatus`, `furthest` in `web/src/features/imports/wizard.ts`), not only those before the open step.

## 2. Verify on the next live run (after F1 is deployed)

These most likely came from F1: with no completed read, the plan is empty. Check each one on a real organisation and
fix what is still wrong.

- [ ] **V1: people.** The People step showed "0 people found".
- [ ] **V2: tasks.** The plan showed 0 tasks.
- [ ] **V3: sprints.** No sprints. Only iterations with both start and end dates become sprints
  (`ProjectInfo.SprintsByPath`); undated ones stay an iteration path. If dated sprints are still missing, that is a bug.
- [ ] **V4: Epics as projects** ([055](055-import-epics-as-projects.md)). The Epic list comes from the plan, so it was
  empty. This is 055's live run.

## 3. To build

- [ ] **B1: one bad item fails the whole run.** Any exception while reading an item ends the run, and the message says
  "it can be run again; it continues from what it finished", which isn't true when the same item fails again. Read
  on: skip the item, count it in the plan's warnings with its key, and keep the run going. Reword the failure message
  for the cases that do stop the run.
- [ ] **B2: types nobody uses.** The Types step lists every type in the process (`_apis/wit/workitemtypes`): Code
  Review Request/Response, Feedback Request/Response, Shared Steps, Shared Parameter, Test Plan/Suite/Case. Leave out
  the types in `Microsoft.HiddenCategory` (`_apis/wit/workitemtypecategories`), and skip by default and collapse the
  types with no items in the read.
- [ ] **B3: the same status once per type.** Statuses are per type (`process/type/state`), so "Done" shows once for
  Epic, Feature, PBI, Bug, Task, Test Case, Technical Debt and more. Group the States step by status name: one choice
  per name sets it for every type, with a per-type override. A larger change to the step: prototype it first
  (AGENTS.md rule 11).
- [ ] **B4: a draft import can't be discarded.** There is no delete for an import, only undo of a committed one. Add
  discarding a draft (no commit yet) on REST, CLI and MCP (ADR-001), with a button in the wizard and on the imports
  list. Decide first: can an import with a running job be discarded (cancel the job), and what happens to its stored
  token and snapshot.
- [ ] **B5: no feedback during the dry run.** While the dry run runs, the preview shows nothing. Show its phase and
  progress the way the import's run view does (`Phases`, `ProgressBar`).
- [ ] **B6: the footer looks like a warning.** The wizard footer uses `--warn` (yellow) for "what's next", which
  reads as a problem. Use the accent (`--acc`, teal) for the next-step state; keep `--warn` for a real blocker or a
  failed plan (`ImportWizard.tsx`, the `warning` footer).
- [ ] **B7: the wizard is cramped.** Reduce type size and spacing a little; the owner checks the result.

## Evidence

- Grafana (production Loki, `{service_name="api"} | detected_level="error"`, 2026-12-16): 6 runs, all the same
  `JsonException` from `AzureDevOpsClient.GetAsync` (the updates call), logged by `ImportJob`. Service version
  `9cce088`.
