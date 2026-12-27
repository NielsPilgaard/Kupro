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
- **What**: §1 is done; §2 lists what to check again on the next live run; §3 lists the work still to do; §4 adds
  QA's import findings from 2026-12-18.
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
- [ ] **V4: Epics as projects** ([055](completed/055-import-epics-as-projects.md)). The Epic list comes from the plan, so it was
  empty. This is 055's live run.

## 3. To build

- [x] **B1: one bad item fails the whole run.** Any exception while reading an item ends the run, and the message says
  "it can be run again; it continues from what it finished", which isn't true when the same item fails again. Read
  on: skip the item, count it in the plan's warnings with its key, and keep the run going. Reword the failure message
  for the cases that do stop the run.
  Built: the Azure DevOps read turns an item it can't read into a `SourceUnread` (snapshot header `unread`); the plan,
  the run report and the CLI show it as "Not read" with its key. A whole read doesn't take it for deleted, and the
  delta cursor stays before it, so the next sync tries it again. A failure of the read as a whole (network, access,
  throttling) still stops the run, and so does a batch of at least two where no item reads (the fault is shared).
  A child whose parent didn't read goes under it once it reads. Other connectors can emit `SourceUnread` the same way
  when they need it.
- [x] **B2: types nobody uses.** The Types step lists every type in the process (`_apis/wit/workitemtypes`): Code
  Review Request/Response, Feedback Request/Response, Shared Steps, Shared Parameter, Test Plan/Suite/Case. Leave out
  the types in `Microsoft.HiddenCategory` (`_apis/wit/workitemtypecategories`), and skip by default and collapse the
  types with no items in the read.
  Built: hidden types are left out of the description and the read. Each type gets `inUse` from one WIQL query
  (`$top=1`) per process and type, so a describe costs one extra request per type. The default mapping skips types
  with `inUse: false`, and the Types step folds them under "N types with no items in the source". A type that gets
  its first item later stays skipped until the owner turns it on; turning a skipped type on clears the delta cursor,
  so the next run reads the whole source.
- [ ] **B3: the same status once per type.** Statuses are per type (`process/type/state`), so "Done" shows once for
  Epic, Feature, PBI, Bug, Task, Test Case, Technical Debt and more. Group the States step by status name: one choice
  per name sets it for every type, with a per-type override. A larger change to the step: prototype it first
  (AGENTS.md rule 11).
- [x] **B4: a draft import can't be discarded.** There was no delete for an import, only undo of a committed one.
  Built: `DELETE /imports/{id}` and `kupro import delete`, with a button in the wizard, on the imports list and on the
  import's page; MCP opts out like the other import writes. The rules are in
  [ADR-019](../docs/adr/ADR-019-import.md) (Re-runs and conflicts). Undo now also works after Finish: the pilot had to
  start over. Also fixed: the web offered Undo only after a run
  had succeeded, so an import that failed half-way left issues nobody could remove there; and Undo and Finish left the
  uploaded CSV or export in storage. Files of imports ended before this fix are still there (see "Next for §3").
- [x] **B5: no feedback during the dry run.** While the dry run runs, the preview shows nothing. Show its phase and
  progress the way the import's run view does (`Phases`, `ProgressBar`).
  Built: the dry run saves how many items it has read every 2 seconds (`counts.read`) and marks the end of the read
  (`counts.readFinished`). The rail shows two phases (reading the source, working out the plan) and the count. The
  source gives no total up front, so the bar moves by phase, not by item.
- [x] **B6: the footer looks like a warning.** The wizard footer uses `--warn` (yellow) for "what's next", which
  reads as a problem. Use the accent (`--acc`, teal) for the next-step state; keep `--warn` for a real blocker or a
  failed plan (`ImportWizard.tsx`, the `warning` footer).
  Built: the footer has a `tone`. Open decisions and missing input are a next step (accent, arrow); taken or missing
  project keys and a failed plan warn.
- [ ] **B7: the wizard is cramped.** Reduce type size and spacing a little; the owner checks the result.

**Next for §3:** B3 (prototype the grouped States step first), a one-off cleanup of the uploaded files
(`{workspace}/imports/{import}/source`) of imports undone or finished before B4 (or deleted
just as the API stopped, during an upload), B7 (with the owner). On a phone the footer's next-step text still wraps over several lines in
`text-md`; B7 is the place to fix it.

**Open from the PR #142 review:**
- Items of a hidden type imported before B2 show as "deleted in source" on a whole read, since the read no longer sees
  them. The fix needs a "seen but not imported" list in the snapshot header.
- An unread item between an Epic and its descendants hides the Epic's mapping or exclusion from them. Holding the
  descendants back conflicts with the delta cursor; it needs its own design.
- Finish and auto-sync's 30-day idle shutdown ignore items still waiting as not read.

## 4. QA findings (2026-12-18)

QA found that people are now read and imported (so V1 holds), and found three more problems.

- [x] **Q1: imported people don't show on the import.** The import's People tab lists only placeholders
  (`PeopleTab` in `web/src/features/imports/ImportsPage.tsx`, `status === 'placeholder'`). People the import matched
  to members, or invited, aren't listed, so the tab says "none" although they came in. List everyone the import
  mapped, grouped as matched, invited and placeholder, with the count in the run report. This needs the import's
  people mapping on the import response, because members don't record which import brought them.
  Built: `getImport` returns `people` (source id, member id, `matched`/`invited`/`placeholder`); null on the list.
  Rows the import made show as they are now (an accepted invite stays `invited`, a placeholder merged into a member
  who joined before it was made is `matched`, also after a failed invite); matches come from the saved mapping once a commit ran, since members don't record their import.
  MCP `imports` gained `get` (its opt-out is gone), `kupro import show` prints the counts, and run reports count
  `matched`. Not covered: someone who appeared after the mapping was saved and got a proposed match is in the run's
  count but not in the list; a mapping edited after a commit shows its new targets before the next run; and a run
  restarted mid-way counts a matched person again if they're in batches on both sides of the restart. Fixing these
  needs the resolved pairs stored apart from the rows Undo deletes.
- [x] **Q2: an imported member can't get billing access.** Billing access is set when inviting. The placeholder's
  invite form (`PlaceholderRow` in `web/src/features/members/MembersPage.tsx`, shared by the People tab) has no
  billing checkbox, although `InvitePlaceholderRequest` takes `canManageBilling`. A placeholder itself is refused
  (`member_is_placeholder`), which is right: only people with an account can have billing access. Add the checkbox
  to the form, as on the main invite form. Also check that the toggle works on the member once they've accepted.
  Built: the checkbox is on the placeholder form; `PlaceholderTests` checks the access survives accepting and toggles
  after.
- [ ] **Q3: Product Backlog Items become Tasks under an Epic made a project.** 055 lifts the levels under a ticked
  Epic by one: Feature becomes Epic, PBI becomes Feature, Task stays Task (`HierarchyFit.RaiseUnderEpics`). The
  owner wants that, not PBIs as Tasks. Likely cause: the Epic was ticked on a re-run. Items from an earlier run keep
  their type (`Fixed`, `SourceRead.cs`) and an Epic made a project after its import stays where it is, so PBIs
  imported as Tasks stay Tasks. Reproduce it from the plan of the real organisation. If that is the cause, decide
  whether a re-run may change the type of an item that nobody has edited in Kupro. If not, it is a ranking bug in
  `EpicTree.RankOf`. Either way, add a test with the Scrum process levels (Epic, Feature, PBI, Task).

## Evidence

- Grafana (production Loki, `{service_name="api"} | detected_level="error"`, 2026-12-16): 6 runs, all the same
  `JsonException` from `AzureDevOpsClient.GetAsync` (the updates call), logged by `ImportJob`. Service version
  `9cce088`.
