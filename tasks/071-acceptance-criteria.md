---
title: 'Task 071: Acceptance criteria on an issue'
description: >-
  An issue gets acceptance criteria of its own, apart from the description, on every surface, and the Azure DevOps
  import fills it from its Acceptance Criteria field instead of appending it to the description. Draft from QA on
  2026-12-18: the shape (D1) needs the owner first.
status: 'Todo: decide D1 to D3 first'
phase: 1
depends_on: ['004', '025']
purpose: 'Implementation spec for task 071.'
---

# Task 071: Acceptance criteria on an issue

## TL;DR

- **Why**: QA on 2026-12-18: success or acceptance criteria are a useful field. Today they can only be written into
  the description, and the Azure DevOps import appends its Acceptance Criteria field to the description as a
  section (`AzureDevOpsReading.cs`), so they can't be found, shown or checked on their own.
- **What**: an `acceptanceCriteria` field on issues, shown as its own section in the issue panel, settable on REST,
  CLI, MCP, by voice later, and filled by imports that have it.
- **Where**: `Features/Issues/` (entity, DTOs, migration, search), `IssueCommands.cs`, `create_issues` and
  `update_issues` in `KuproTools.cs` (no new tool), `IssuePanel.tsx` and the new-issue form, the Azure DevOps
  connector, [ADR-008](../docs/adr/ADR-008-work-item-model.md) Issue fields.
- **Not**: custom fields in general; test cases; blocking Done on unchecked criteria.

## Open questions (proposals, for the owner)

- **D1: Shape.** **A (proposal)**: Markdown text, like the description, so `- [ ]` checklists work and imports carry
  over as they are. **B**: a list of criteria, each one checkable, with a count ("2 of 5") on cards. B is nicer to
  look at but needs its own table, endpoints and a merge rule for imports.
- **D2: Which types?** Proposal: all three (epic, feature, task); the panel hides the section while it is empty,
  behind an "Add acceptance criteria" link.
- **D3: Imports.** Proposal: Azure DevOps `Microsoft.VSTS.Common.AcceptanceCriteria` goes to the field. Jira has no
  standard field, so the import mapping lets a custom field go to it. Already imported issues keep the section
  in their description; a re-run doesn't move it.

## Scope (with D1 A)

- `Issue.AcceptanceCriteria` (Markdown, same limits as the description), in the issue response, create and update,
  the activity feed and history, the export, the snapshot import, and the search index (typo-tolerant text, like the
  description).
- The issue panel shows it under the description with the same editor; the new-issue form has it behind "More".
- CLI: `--acceptance` on `issue create` and `issue update`; MCP: an `acceptanceCriteria` property on
  `create_issues` and `update_issues` (ADR-001).
- ADR-008's Issue fields table gets the row.

## Acceptance criteria

- [ ] D1 to D3 decided and recorded here.
- [ ] Acceptance criteria are set and read on REST, CLI, MCP and the web, show in history and are found by search.
- [ ] An Azure DevOps item with Acceptance Criteria arrives with the field set and the description without the section.
- [ ] Export and snapshot import keep it.

## Testing

- Integration: create, update, search, history, export and import round trip, the Azure DevOps mapping.
- Vitest: the panel section, empty and filled.
