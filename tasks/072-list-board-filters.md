---
title: 'Task 072: Filter and sort the project list and board'
description: >-
  A filter and sort bar on a project's List and Board (Tavle): state, type, assignee, label, priority, sprint and
  text, kept in the URL, with sorting on the list. The API already filters; this is the web, so it is prototyped
  first. From QA on 2026-12-18.
status: 'Todo: prototypes first'
phase: 1
depends_on: ['007', '009']
purpose: 'Implementation spec for task 072.'
---

# Task 072: Filter and sort the project list and board

## TL;DR

- **Why**: QA on 2026-12-18: a project's List and Board can't be filtered or sorted. The page passes only
  `project` and `assignee` from the URL (`ProjectIssuesPage` in `web/src/features/issues/IssuePages.tsx`).
- **What**: a bar above the list and board with filters (state, type, assignee, label, priority, sprint, parent,
  free text) and, on the list, a sort (rank, priority, due, updated, created, effort). All in the URL.
- **Where**: the web (`IssuePages.tsx`, `IssueList.tsx`, `Board.tsx`, `web/src/api/issues.ts`) and
  `Features/Issues/` for what the API lacks. `IssueQuery` takes `q` with `type: state: assignee: sprint: label:
  parent:` and the `project` and `state` lists, but each token takes one value (a second `label:` is refused, and
  `label:bug,urgent` is one name), and there is no priority filter (`priority:` is free text). `IssueSort` has
  updated, created, priority, rank and relevance; due and effort are new (keyset-paginated and indexed, ADR-010).
- **Not**: saved views; the table mode's columns and grouping ([task 066](066-list-table-mode.md)), which reuses
  this bar; the projects list page, unless the owner means that too (QA wrote "Projects/List/Tavle").

## Scope

### 1. Prototypes first

2–3 clickable prototypes in `prototypes/list-filters/` (AGENTS.md rule 11), for example: chips with a "+ Filter"
menu; a typed query line with completions (the search syntax, `state:todo label:bug`); a side filter panel. Each
shows the list and the board, the empty result, and a 360 px phone. The owner's pick is recorded here before any
`web/` code. 066's prototypes should use the picked bar.

### 2. Behaviour

- Filters combine with AND; several values in one filter with OR.
- On the board, a state filter hides columns; sort is the board's rank and isn't offered.
- The URL holds the filters and sort, so links, reloads and Back work; a "Clear" resets them.
- Keyboard: `f` focuses the bar ([design guide](../docs/design-guide.md) shortcuts; check `f` is free).
- Counts in the list's state groups follow the filters.
- Agents already filter through `search_issues` and `kupro issue list`; what `IssueQuery` gains, the CLI and MCP
  get too (ADR-001).

### 3. API

- A `priority:` token and query parameter, with the issue's priorities.
- Several values per filter, OR-ed: a list form for `label`, `assignee`, `sprint`, `parent`, `type` and `priority`
  (for example `label:bug|urgent`, or repeated query parameters), so a label name with a comma stays one name.
  Pick the form with the search syntax's owner in mind and document it in the `search_issues` description.
- The due and effort sorts.
- Tests: each new filter alone and combined with AND; OR within a filter; the sorts' keyset pages; the parity
  test.

## Acceptance criteria

- [ ] A prototype is picked by the owner and recorded here.
- [ ] The list and board filter by every field above, and the list sorts by every option above.
- [ ] Filters and sort live in the URL and survive a reload.
- [ ] Filtering a project with 2,000 issues stays within the latency budget
  ([ADR-010](../docs/adr/ADR-010-performance-budget.md)).
- [ ] All strings through i18n (ADR-011).

## Testing

- Vitest: filters to query, URL round trip, Clear.
- Playwright: filter the board by label, then sort the list by due date, reload, both stay.
