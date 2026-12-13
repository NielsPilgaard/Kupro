---
title: 'Task 055: Import Epics as projects'
description: >-
  A third answer to the import's hierarchy question: the owner ticks which top-level items (Azure DevOps Epics, Jira
  Initiatives) become Kupro projects of their own, so the levels under them fit without folding. Draft: settle the open
  questions and pick a prototype before building.
status: 'Todo'
phase: 1
depends_on: ['023', '025']
purpose: 'Implementation spec for task 055.'
---

# Task 055: Import Epics as projects

## TL;DR

- **Why**: many teams have one Azure DevOps project for everything and use Epics for what Kupro calls projects:
  products, clients, platforms. Today one source project becomes one Kupro project
  ([ADR-019](../docs/adr/ADR-019-import.md) Shape), so those teams get a single huge project and have to fold a level.
- **What**: next to the two folds, a third choice, **Epics become projects**. The owner ticks which Epics. Under a
  ticked Epic, Feature → Epic, Story → Feature and Task → Task, which is exactly Kupro's three levels.
- **Seen in a real organisation** (counted 2026-12-12): one Scrum project with about 4,200 items. 18 Epics, 83 % of the items under
  one, 17 % under none, 47 % of them four levels deep. One finished Epic holds more than half of all items.
- **Status**: draft. Changes ADR-019, so the open questions come first, then a prototype (AGENTS.md rule 11).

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

Each has a recommendation. Settle them in ADR-019 before building.

- **OQ-1: items under no Epic.** Recommended: the source project's own Kupro project, as today. It is made only if
  something lands in it.
- **OQ-2: an item moves to another Epic between two runs.** Recommended: the issue keeps its project and key, and the run report
  lists it. Moving it would change a key people may have used already.
- **OQ-3: the Epic's own content.** A project has a name and a description of up to 2,000 characters, but no comments, attachments, state or
  history. Recommended: also import the Epic as a childless Epic in its project, related to its children like a folded top, so nothing is lost.
  The project gets the Epic's title as its name.
- **OQ-4: an Epic under another item.** It happens in real data (an Epic under a Feature or a Story). Recommended: only
  Epics with no Epic above them can be ticked, and the item above is kept as a `relates` relation.
- **OQ-5: a new Epic after the first run.** Recommended: it goes to the source project's own project, and the plan
  says there is a new Epic to decide on. A run never makes a project nobody asked for.
- **OQ-6: other sources.** Recommended: offer it for any four-level source, since the rule is about levels, not names.
  Test on Azure DevOps and Jira Initiatives first.
- **OQ-7: which Epics are ticked at first.** Recommended: none, like the folds, with a "tick all open Epics" button.

## Acceptance criteria

- [ ] The open questions are answered in ADR-019.
- [ ] A prototype in `prototypes/import-epics/` is picked by the owner and recorded here.
- [ ] A four-level source with ticked Epics imports with no folded or re-parented items under them; plan and commit agree.
- [ ] Items under no Epic, and under an Epic that isn't ticked, land in the source project's own project.
- [ ] A left-out Epic brings nothing over, and the plan counts what it skipped.
- [ ] A delta run puts a changed item whose parents didn't change in the right project.
- [ ] An item moved to another Epic, and an Epic added after the first run, do what OQ-2 and OQ-5 say.
- [ ] 25,000 items plan within the time a plan takes today, plus 20 %.
- [ ] One live run against a real organisation, with the result checked by its owner.

## Out of scope

- Epics as projects for issues already in Kupro (moving an Epic to its own project).
- Area paths as projects: they stay labels.
