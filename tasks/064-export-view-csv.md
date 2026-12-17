---
title: 'Task 064: Export the current list or plan as CSV'
description: >-
  Download what you are looking at, the filtered issue list or the plan's cards, as a CSV that opens in Excel. For
  members and guests, on web, REST and CLI; MCP opts out because agents read the same data as JSON.
status: 'Todo: decide D1 first'
phase: 1
depends_on: ['009', '011', '016', '061']
purpose: 'Implementation spec for task 064.'
---

# Task 064: Export the current list or plan as CSV

## TL;DR

- **Why**: people who used to own the plan in a spreadsheet still need it there now and then: to report upward, to
  work offline, to paste into a funding report. Today only an Owner can export, and only the whole workspace
  ([task 016](completed/016-workspace-export.md)).
- **What**: an **Export CSV** action on the list (current filter) and the plan (current projects and horizon).
- **Where**: a small `Features/Exports` endpoint reusing task 016's CSV writer, `web/src/features/issues`,
  `web/src/features/plan`, `kupro issue export`, `kupro plan --csv`.
- **Not**: xlsx, colours or formatting, import of the file back (that is CSV import, [ADR-019](../docs/adr/ADR-019-import.md)),
  scheduled exports.

## Scope

- Format as task 016: UTF-8 with BOM, CRLF, RFC 4180, formulas neutralised, dates `yyyy-MM-dd`; separator and decimal
  mark per D1.
- **List**: `GET …/issues/export.csv` with the list endpoint's full filter set (`q` and the separate project,
  assignee, state … parameters), so the file holds exactly the rows the list shows → key, type, parent key, title,
  state, priority, effort, child effort, progress (done/total), start, due, labels, assignee, sprint, URL. Rows in tree order when
  [task 061](061-list-table-mode.md)'s `order=tree` is given. Capped at 10,000 rows with a clear error past it.
- **Plan**: `GET …/plan/export.csv?from&to&project&epic` → one row per epic and feature card in that range, project
  and epic focus (`?epic=`, as on screen; folding is display only, so folded features are still rows): project, key,
  type, title, state, start, due, effort, remaining ([task 062](062-plan-remaining-work.md) when built), progress,
  health flags.
- Who: Members and guests (guests already read everything, [ADR-013](../docs/adr/ADR-013-seats-billing.md)).
- Parity: CLI `kupro issue export [query] -o file.csv`, `kupro plan --csv`. MCP opts out with a reason in the parity
  test: an agent gets the same rows from `search_issues` and `get_plan`. The list's child effort and progress come from
  [task 061](061-list-table-mode.md)'s roll-ups on `IssueSummary`, which `search_issues` returns too, so the list export
  waits for them.
- Filename: `<workspace>-<view>-<yyyy-MM-dd>.csv`.

## Decisions to make

- **D1: Danish Excel.** A comma-separated file opened by double-click in Excel with Danish regional settings (list
  separator `;`, decimal comma) lands in one column. Options: (a) the separator and decimal mark follow the person's
  language, `;` and `,` for Danish, `,` and `.` for English, with `?sep=comma|semicolon` to override and the CLI
  defaulting to comma (proposal); (b) always comma, and the export dialog says how to import it (Data → From Text/CSV,
  delimiter comma); (c) a `sep=,` first line, which Excel honours but which makes it ignore the BOM, so æøå break.

## Acceptance criteria

- [ ] The CSV of a filtered list opens in Excel (Danish locale) with æøå intact and the same rows as the screen.
- [ ] The plan CSV has one row per epic and feature card in its range, project and focus, folded ones included, with
      the same effort and progress as the cards.
- [ ] A guest can export; a token from another workspace gets 404.
- [ ] The parity test passes with the MCP opt-out recorded.

## Testing

- API: columns and escaping, formula neutralising, the row cap, guest access, tenancy; the D1 pick for a Danish and
  an English user (separator, decimal mark).
- E2E: download from list and plan, file opened and parsed.
