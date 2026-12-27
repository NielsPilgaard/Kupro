---
title: 'Task 084: Imported versions with a date become milestones by default'
description: >-
  ADR-019 says a source version with a date becomes a milestone, but the proposed mapping never sees the versions, so
  the list is always empty for Jira and GitHub. The default is decided when the snapshot is read instead.
status: 'Done'
phase: 1
depends_on: ['023', '024']
purpose: 'Implementation spec for task 084.'
---

# Task 084: Imported versions with a date become milestones by default

## TL;DR

- **Why**: a team that switches from Jira or GitHub gets a delivery plan without its release dates, although
  [ADR-019](../../docs/adr/ADR-019-import.md) promises them. The plan is what they switch for.
- **What**: dated versions become milestones unless the mapping says otherwise.
- **Where**: `Features/Imports/ImportMapping.cs`, `ImportCommit.cs` (the milestones step), `ImportCommit.Plan.cs`,
  `ImportService.Csv.cs`.
- **Not**: a wizard step to pick versions, undated versions, restructuring the connectors ([089](../089-import-source-module.md)).

## Cause

`ImportMappingDefaults.Propose` reads `header.Versions`. When connecting, it is called with a `SourceDescription`, which
has no versions, and an uploaded snapshot loses them on the same path. The connector tests pass because they propose from
a snapshot header. Only the Kupro export works, through its own workaround.

## Scope

- `MilestoneVersions` left out of a mapping means "every version with a date", decided when the snapshot is planned and
  committed, where the versions are known. A given list, also an empty one, wins.
- The rule applies to every source, Linear's project milestones included, as ADR-019 has it. The Jira and GitHub copies go.
- Mappings saved before this change hold an empty list and keep it, so syncing an existing import adds nothing
  unasked. Say in the import docs how to turn it on: leave the field out of the mapping.
- The dry run lists the milestones that will be made.
- The Kupro export keeps importing its own milestones as today.

## Acceptance criteria

- [x] A new Jira import and a new GitHub import through the API, with the proposed mapping, make a milestone of each
      dated version and none of the undated ones.
- [x] The same holds for an uploaded snapshot.
- [x] The dry run shows the milestones before anything is written.
- [x] A mapping with an empty list makes none.
- [x] Running the import again makes no duplicates.

## Testing

- `ImportCommitTests`: the path the wizard takes (describe, propose, plan, commit) with dated and undated versions, for
  Jira, GitHub and an uploaded snapshot. This is the path no test covers today.
- Mapping JSON: the field left out, empty and filled survive saving and reading.

## Built (2026-12-27)

The bug was reproduced first: Jira, GitHub and an uploaded snapshot each planned 0 milestones with the proposed mapping.

- `MilestoneVersions` is nullable; null is "every version with a date" (`MappedSource.IsMilestone`), used by the plan and
  the commit alike. The Jira, GitHub and Kupro export copies are gone: the export's milestones are dated versions too.
- The default skips versions of a source project the scope leaves out, also when it shares a Kupro project with one that
  is read. A given list is taken as it stands.
- The plan has a new `milestones` list (project, name, date; the first 100 by date) next to `milestonesToCreate`. The
  wizard's Review step shows it as a table, the live plan shows the count, and `kupro import plan` lists them.
- How to turn it on for an older import: [import-format.md](../../docs/import-format.md#choosing-milestones).
