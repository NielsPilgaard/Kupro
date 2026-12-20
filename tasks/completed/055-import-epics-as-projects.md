---
title: 'Task 055: Import Epics as projects'
description: >-
  A third answer to the import's hierarchy question: the owner ticks which top-level items (Azure DevOps Epics, Jira
  Initiatives) become Kupro projects of their own, so the levels under them fit without folding. Built; one live run
  against a real organisation is left.
status: 'Done'
phase: 1
depends_on: ['023', '025']
purpose: 'Implementation spec for task 055.'
---

# Task 055: Import Epics as projects

## TL;DR

- **Why**: many teams have one Azure DevOps project for everything and use Epics for what Kupro calls projects:
  products, clients, platforms. Today one source project becomes one Kupro project
  ([ADR-019](../../docs/adr/ADR-019-import.md) Shape), so those teams get a single huge project and have to fold a level.
- **What**: next to the two folds, a third choice, **Epics become projects**. The owner ticks which Epics. Under a
  ticked Epic, Feature → Epic, Story → Feature and Task → Task, which is exactly Kupro's three levels.
- **Seen in a real organisation** (counted 2026-12-12): one Scrum project with about 4,200 items. 18 Epics, 83 % of the items under
  one, 17 % under none, 47 % of them four levels deep. One finished Epic holds more than half of all items.
- **Status**: built 2026-12-14, see [Progress](#progress). The decisions are in
  [ADR-019 Epics as projects](../../docs/adr/ADR-019-import.md#epics-as-projects). Left: one live run.

## Progress

- **Prototype**: the owner picked [03 In the Projects step](../../prototypes/import-epics/03-in-projects.html) on
  2026-12-14. Runners-up: 01 Third choice (next to the two folds) and 02 Sort the Epics (a step of its own).
- **Built**: mapping, plan, commit and re-runs in the API; the Projects step, Review and the run report in the web app;
  the Epics with their IDs and item counts in `kupro import plan`; the plan in MCP (the first 50 Epics); the
  `/switch/azure-devops` copy in both languages.
- **Different from the Scope below**, because of the pick: `fold` has no third value. Epics are decided one by one under
  their project, and `fold` still applies to whatever isn't in an Epic's project. Leaving an Epic out is
  `scope.skipEpics`.
- **Choices made while building**: the plan lists at most 500 Epics, those already decided first; an item's project is
  worked out in memory after one pass over the snapshot, not in two passes; a ticked Epic's children get no label with its
  name, since the project already groups them.
- **Known limit**: with a cutoff for closed items, the source doesn't send old closed parents, so an item whose only
  path to its Epic runs through one lands in the source project's own project.
- **Plan time**, 25,000 items, in memory, median of 10: 277–289 ms before, 305–315 ms after.
- **Next**: the live run ([manual steps](../manual-steps.md)), then close this task.

## Scope

### Mapping

- `fold` gets a third value, `projects`, and the mapping a new `epicProjects`: source item ID → project target (key,
  name, existing or new), with the same key rules as `projects`.
- The wizard needs the top-level items before it can offer them. The description has no items, so the **plan** lists them,
  from the stored snapshot: ID, title, state, number of items under it. A re-plan doesn't read the source again.
- An Epic that isn't ticked stays an Epic in the source project's own Kupro project, with its tree folded like `bottom`.
- An Epic can be left out with everything under it (a finished "legacy" Epic), as `scope.skipTypes` does for types.

### Which project an item belongs to

- `MappedSource.Project` takes a source project today. It has to take the item and follow its parents to the ticked
  Epic. Its callers: `SourceRead.ReadAsync`, and in `ImportCommit` the issue rows, `SprintOf` and the capacity.
- Items stream in any order, so the whole parent tree is needed before the first project is known: a first pass over
  the snapshot for IDs and parents, then today's pass.
- A delta run holds only changed items. The rest of the tree comes from `ImportedItem.SourceParent`, as the fit's does.
- `HierarchyFit` treats a ticked Epic as gone: its children become roots, and the levels under it move up one.

### The rest

- **Keys**: `#4567` becomes `<epic's project key>-4567`. Numbers are unique in the organisation, so they never collide. Aliases
  stay as they are.
- **Sprints**: one per Kupro project with the same name and dates, as for a sprint that spans projects (ADR-019).
- **Undo**: projects made from Epics are deleted like any project the import made.
- **Surfaces**: the mapping file covers the CLI, the plan covers MCP (ADR-001). The CLI prints the Epics with their counts.
- **Site**: `/switch/azure-devops` says Epics can become projects (EN/DA).

## Open questions

None. The owner answered OQ-1 to OQ-7 on 2026-12-14, all as recommended; the answers are in
[ADR-019 Epics as projects](../../docs/adr/ADR-019-import.md#epics-as-projects).

## Acceptance criteria

- [x] The open questions are answered in ADR-019.
- [x] A prototype in `prototypes/import-epics/` is picked by the owner and recorded here.
- [x] A four-level source with ticked Epics imports with no folded or re-parented items under them; plan and commit agree.
- [x] Items under no Epic, and under an Epic that isn't ticked, land in the source project's own project.
- [x] A left-out Epic brings nothing over, and the plan counts what it skipped.
- [x] A delta run puts a changed item whose parents didn't change in the right project.
- [x] An item moved to another Epic, and an Epic added after the first run, do what ADR-019 says.
- [x] 25,000 items plan within the time a plan takes today, plus 20 %.
- [x] One live run against a real organisation, with the result checked by its owner (2026-12-20).

## Out of scope

- Epics as projects for issues already in Kupro (moving an Epic to its own project).
- Area paths as projects: they stay labels.
