---
title: 'Task 066: Table mode for the issue list'
description: >-
  A spreadsheet-like mode of the issue list: grouped by epic and feature, fixed columns for state, effort with roll-up,
  progress, start and due, edited inline from the keyboard. For leads who plan in spreadsheets today. Prototypes first.
status: 'Todo'
phase: 1
depends_on: ['004', '007']
purpose: 'Implementation spec for task 066.'
---

# Task 066: Table mode for the issue list

## TL;DR

- **Why**: leads who plan in a spreadsheet keep a feature list with columns: group, feature, estimate, start,
  delivery, status. Kupro's list is grouped by state and shows no dates, so they keep the sheet and the two drift. To
  give up the sheet they need the same overview in Kupro and the same feeling of control: see every number, change it
  in place.
- **What**: a second mode of the list, **Table**, beside today's mode. Rows grouped by epic › feature › task, fixed
  columns, inline editing, keyboard like a sheet.
- **Where**: `web/src/features/issues/IssueList.tsx` (or a sibling `IssueTable.tsx`), the list query and
  `IssueSummary` (`Features/Issues/IssueDtos.cs`) for roll-ups.
- **Not**: custom columns or fields ([product.md](../docs/product.md) "Out"), formulas, a pivot of tasks by label,
  bulk paste from Excel, two-way sync with a spreadsheet.

## Scope

### 1. Prototypes first

A new screen mode, so 2–3 clickable prototypes in `prototypes/list-table/` (AGENTS.md rule 11), with a realistic
plan: 6 epics, 30 features, 300 tasks, some undated, some without effort. The owner's pick is recorded here before any
`web/` code.

### 2. Rows and grouping

- Group by: **State** (today) or **Parent** (new). The choice lives in the URL, beside the filters.
- Parent grouping: epic rows, their features indented, tasks under each feature. A task whose parent is an epic
  ([ADR-008](../docs/adr/ADR-008-work-item-model.md) allows it) sits under that epic, after its features. Issues without
  a parent go under "No epic" / "No feature". Each level folds; "collapse all" leaves epics and features.
- Same filters and search as the list today (`project`, `label`, `state`, `parent`, …).

### 3. Columns (fixed set)

| Column | Notes |
|---|---|
| Key, title | As in the list |
| State | |
| Effort (h) | Own estimate; on epics and features the child roll-up beside it, as the issue panel shows it ([ADR-008](../docs/adr/ADR-008-work-item-model.md)) |
| Progress | Done children / total, on epics and features |
| Start, due | Empty cells show as empty, not "–" |
| Labels, assignee | |

Column widths may be resized; which columns show is not configurable.

### 4. Inline editing

- Editable cells: title, state, effort, start, due, assignee. Each commit is a plain issue update, optimistic, with the
  realtime echo reconciling.
- Keyboard: arrows move the cell cursor, Enter or typing starts an edit, Enter commits and moves down, Tab moves right,
  Esc cancels. Dates accept `31-01-2027`, `2027-01-31` and `31/1`.
- Validation errors (start after due, a type change that breaks the hierarchy) show on the cell, not as a toast.
- Guests see the table read-only.

### 5. API

- `IssueSummary` gains roll-ups for epics and features: `ChildEffort`, `ChildDone`, `ChildTotal`. Computed in the same
  query (grouped subquery), no N+1 ([ADR-010](../docs/adr/ADR-010-performance-budget.md)).
- Parent grouping needs whole groups: the list endpoint gets `order=tree` (parent before children, siblings by rank),
  still paged by cursor. The CLI (`kupro issue list --tree`) and MCP `search_issues` get the same option, so an agent
  can print the table an owner sees (parity, [ADR-001](../docs/adr/ADR-001-agent-parity.md)).

### 6. Phone

Below the tablet breakpoint the table falls back to today's rows, grouped by parent; editing goes through the issue
panel.

## Open questions

- **D1**: Table as its own route (`/issues/table`) or a toggle on the list? Proposal: a toggle, remembered per user.
- **D2**: Should tasks show by default in parent grouping, or only epics and features with tasks on expand?
  Proposal: features expanded, tasks folded.
- **D3**: Effort cell on epics and features: edit the own estimate only (proposal), or offer to spread it over tasks?

## Acceptance criteria

- [ ] The owner's prototype pick is recorded in this file.
- [ ] A project with 6 epics, 30 features and 300 tasks opens in Table mode grouped by parent within the list budget
      ([ADR-010](../docs/adr/ADR-010-performance-budget.md)).
- [ ] Effort, start, due and state change from the keyboard alone; another open tab sees the change without reload.
- [ ] Epic and feature rows show own estimate, roll-up and progress that match the issue panel.
- [ ] `kupro issue list --tree` and `search_issues` with tree order return the same rows and roll-ups.
- [ ] EN and DA; tokens only.

## Testing

- API: roll-ups with canceled children left out, by the rule from [task 085](completed/085-counting-effort.md), so table and
  panel agree; tree order across pages, query count per page.
- Web: keyboard navigation and editing, validation on the cell, read-only for guests; parent grouping with a task
  directly under an epic (under that epic) and a parentless one (under "No feature").
- E2E: `@flow:list-table` on desktop; the phone fallback on the `mobile` project.
