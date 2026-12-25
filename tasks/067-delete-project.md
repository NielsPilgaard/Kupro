---
title: 'Task 067: Delete a project'
description: >-
  Owners permanently delete a project with everything in it, after typing its key to confirm, so test and abandoned
  projects can go. On REST, CLI, MCP and the web. Draft from QA on 2026-12-18: the open questions need the owner
  before building.
status: 'Todo: decide D1 to D4 first'
phase: 1
depends_on: ['003', '060']
purpose: 'Implementation spec for task 067.'
---

# Task 067: Delete a project

## TL;DR

- **Why**: QA on 2026-12-18 needs to remove whole projects while testing, and real teams need it for test and
  abandoned projects. Today a project can't be deleted. The only way is undoing the import that created it, which
  removes it only when nothing else uses it (`ImportService.Undo.cs`).
- **What**: an Owner-only, permanent delete of a project and everything in it: issues, sprints, milestones,
  meetings, the hour budget, capacity, feedback keys, comments and files. The confirmation counts what goes and
  asks for the project's key.
- **Where**: `Features/Projects/` (rule, service, endpoints), the CLI's project commands, the MCP tool chosen in D4,
  and project settings in the web.
- **Not**: a trash or restore, archiving (a separate idea), deleting a workspace.

**For testing now**: projects that came from an import go with Undo on the import's page, as long as nothing was
added to them afterwards. Undo works on the whole import, not one project: it deletes the import's issues in every
project it created, deletes those projects when nothing else is left in them, and ends the import. Once the import
is finished, Undo is gone.

## Open questions (proposals, for the owner)

- **D1: Does logged time block it?** [Task 060](completed/060-delete-issue.md) D3 refuses an issue with time entries,
  because they are a record ([ADR-021](../docs/adr/ADR-021-time-registration.md)). Proposal: same here. A project
  with time can't be deleted and the dialog says how many hours block it. For testing, test projects rarely have
  time. ADR-021 keeps entries and their history for six years while the workspace exists, so deleting them to
  clear the way is not an option without changing that ADR first.
- **D2: Do closed sprints block it?** 060 D4 refuses because a closed sprint's report would change. When the whole
  project goes, its sprints go too, so no report is left to be wrong. Proposal: no block.
- **D3: Who?** Proposal: Owners only, no setting. The roles are Owner, Member and Guest; a project's creator who is
  a Member can't delete it.
- **D4: The MCP tool.** Proposal: its own `delete_project` tool (`Destructive = true`, with `dryRun`), as 060 D7 does
  for issues, so approving one delete doesn't approve the other. The tool count has no limit since 2026-12-18
  ([ADR-001](../docs/adr/ADR-001-agent-parity.md) IMP-003); `tools/list` has to stay under its byte limit. The
  alternative is an MCP opt-out, since agents rarely need to delete projects.

## Scope (after the decisions)

- `GET …/projects/{key}/deletion` returns the counts and the blockers; `DELETE …/projects/{key}` returns `204`.
  `[WorkspaceRole(Owner)]`.
- The delete runs in one transaction, in dependency order, the way the import's undo does. It removes import links
  to the project too, so a later re-run of that import creates it again instead of failing.
- A trace stays as in 060 D6: workspace, key, who, when, the surface, never the name.
- The project's key becomes free again.
- Realtime: open views of the project show "This project was deleted" and go to the projects list.
- CLI: `kupro project delete KEY`, which asks for the key unless `--yes`. Web: project settings, a danger section
  with the counts and a field for the key.

## Acceptance criteria

- [ ] D1 to D4 decided and recorded here.
- [ ] An Owner deletes a project on REST, CLI, MCP and the web; a Member or Guest gets `403`.
- [ ] Every row that belonged to the project is gone, and a re-run of the import that made it creates it again.
- [ ] The confirmation counts what goes and needs the key.

## Testing

- Integration: delete with every kind of child row; the blockers from D1 and D2; tenancy (another workspace's
  project with the same key stays); the import re-run after a delete.
- Playwright: delete a project from settings, then land on the projects list.
