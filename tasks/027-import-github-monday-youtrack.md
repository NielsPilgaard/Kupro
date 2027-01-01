---
title: 'Task 027: Import from GitHub Issues, Monday and YouTrack'
description: >-
  Wave 3 connectors for the import framework: GitHub Issues (with sub-issues, issue types and Projects fields),
  Monday boards, and YouTrack (Cloud and self-hosted), with their default mappings.
status: 'In progress'
phase: 1
depends_on: [023]
purpose: 'Implementation spec for task 027.'
---

# Task 027: Import from GitHub Issues, Monday and YouTrack

## TL;DR

Decisions are in [ADR-019](../docs/adr/ADR-019-import.md); the pipeline is [task 023](completed/023-import-framework.md). Three
connectors that can ship one at a time: each is a separate PR.

## Progress

GitHub Issues is in: `Kupro.Import/GitHub` (`GitHubConnector`, client), registered in `ImportSources` and as
`kupro import github [--url <ghes>] [--local]`, tested in `GitHubConnectorTests` against `FakeGitHub` and end to end in
`ImportCommitTests.GitHub`. Notes on what it does:

- The address is github.com unless `--url` names a GitHub Enterprise Server (its API under `/api/v3`) or a GitHub
  Enterprise Cloud tenant with data residency (`acme.ghe.com`, API at `api.acme.ghe.com`). Pages follow `Link`; the
  primary rate limit waits for `x-ratelimit-reset`, a secondary one for `Retry-After`, or a minute when only the body
  names it.
- Describe lists the token's repositories with issues on (key = repository name), org issue types (disabled ones
  left out, plus a plain "Issue" type), four statuses (open, closed, closed as not planned, closed as duplicate) and
  each repository's assignable users (bots flagged).
- The read holds one repository's issues at a time, so a sub-issue gets its parent from the parent's sub-issue list.
  A delta asks each changed issue without a parent in the read for its parent (`/parent`), so an unchanged parent
  isn't read as the sub-issue having moved out. A parent in another repository is not picked up on a full read.
  Item key `owner/repo#89` keeps the number and is an alias, as is the issue URL. Pull requests are skipped. The first
  assignee is the assignee; with more, all logins go in the `assignees` field. Milestones are versions; dated ones
  become milestones by default.
- Comments come from the repository-wide comment list, events from the repository-wide event list: closed (with its
  reason), reopened, assigned, unassigned, renamed, milestoned and labeled. Label sets are worked out backwards from
  the labels now. Delta reads use `since` (issues, comments) and drop older events.

- Issue dependencies: an issue whose summary has blockers gets one `dependencies/blocked_by` call; each blocker
  blocks it.
- References in text: `#89` resolves within the item's own repository, `owner/repo#89` across repositories
  (`ImportReferences`, `ImportCommitTests.GitHub`).

- Projects (v2) boards (`GitHubBoards`, GraphQL at `/graphql`, on a server `/api/graphql`): Describe lists each
  repository owner's projects as `Boards`, with each one's Status options as statuses scoped to it (`SourceStatus.Board`;
  the wizard shows only the picked board's, and a snapshot keeps only those). The owner picks one in the wizard's
  Projects step (`ImportScope.Board`) or with `kupro import github --local --board <title|ID>`. Its Status option is an
  open issue's status (a closed issue keeps how it closed), its first Iteration field gives sprints (completed ones
  closed) and the item's sprint, and a number field named Estimate, Points or Size (else the only number field) gives
  points. A delta also reads the issues whose board item changed since the cursor. An owner whose projects the token
  may not read has none; a picked board the token can't read fails the read with what token it needs.

Not done: the recorded fixtures and live run (a sandbox, a manual step). Board limits: other project fields stay
behind, the owner can't pick the number field (Monday's column mapping may make that generic), and an issue taken off
the board keeps its last board status until it changes in GitHub. The site page is in: `/switch/github` and
`/da/skift/github`.

**Sandbox (GitHub)**: a free organisation with issue types on, one repository and a fine-grained token (Issues and
Metadata, read). Seed issues, sub-issues, labels, milestones (one dated), assignees, comments, a pull request, and
issues closed as completed, not planned and duplicate.

Known cost: a delta still reads the repository-wide event list, and a repository's issues are held in memory while
its sub-issue parents are worked out.

YouTrack is in: `Kupro.Import/YouTrack` (`YouTrackConnector`, client), registered in `ImportSources` and as
`kupro import youtrack --url <address> [--local]`, tested in `YouTrackConnectorTests` against `FakeYouTrack`.

- The address is the one people open (`https://acme.youtrack.cloud`, `https://host/youtrack`); the API is under `/api`.
  Lists page with `$skip`/`$top`.
- Describe reads each project's custom fields: State values become statuses (resolved ones with category `done`),
  Type values item types (plain "Issue" for a project without Type), and the other enum, user, number, date and text
  fields become source fields. Archived projects are listed but read only when named.
- Items keep `PROJ-123`. Type, State, Priority, Assignee, Estimation (minutes → seconds) and Due Date fill the item;
  Spent time goes to the `spentTime` field (hours, details block only). Tags are labels. A Subtask link gives the
  parent; Depend becomes blocks, Duplicate duplicates, the rest relates, each link once. A file shown by name in
  Markdown points at its signed URL, so the import re-hosts it. Sprints come from agile boards; an issue in several
  sprints is in the latest.
- Activities (`activitiesPage`, custom fields and summary) are changes. A delta queries `updated:` a day early (the
  query reads dates in the token user's time zone) and keeps what changed since the cursor.
- Default mapping (`ImportMappingDefaults.YouTrack`): resolved states are Done, or Canceled when named for dropped work
  (Duplicate, Won't fix, Obsolete, Can't Reproduce, Incomplete); unresolved ones go by name.

- Links are read from the outward side, which YouTrack names "is required for" (blocks) and "is duplicated by" (the
  other issue duplicates this one). A delta reads activities from the cursor (`start`). End to end in
  `ImportCommitTests.YouTrack`.

Not done for YouTrack: the recorded fixtures and live run (a sandbox, a manual step). The site page is in:
`/switch/youtrack` and `/da/skift/youtrack`.

**Sandbox (YouTrack)**: a free Cloud instance with one project and a permanent token. Seed every default field (Type,
State, Priority, Assignee, Estimation, Spent time, Due Date), a custom enum field, tags, subtasks, depends, duplicate
and relates links, comments, an image attachment shown in a description, an agile board with two sprints.

Monday is in: `Kupro.Import/Monday` (`MondayConnector`, GraphQL client), registered in `ImportSources` and as
`kupro import monday [--local]`, tested in `MondayConnectorTests` against `FakeMonday`.

- Boards are projects (subitem boards and deleted boards are not; archived ones are read only when named). Groups are
  items of type `group` with the board's items under them, and every item carries its group title in the `group`
  field: the default maps groups to Epics; skipping the type and adding `group` to the label fields makes them labels.
  Subitems are items of type `subitem` under their item (a checklist by default), with their own board's status.
- Column mapping in the wizard: three directions in [prototypes/monday-columns/](../prototypes/monday-columns/index.html)
  (preview an item, label the columns, ask only when unsure). **Picked 2026-11-21: 03, ask only when unsure.** The
  owner must see how to go on and not miss anything: a Columns step after Projects, one sentence per board, a plain
  question where Kupro isn't sure, and Next waits for the answers. Describe lists every status column's labels, and
  the States step shows only the picked columns' ones.
- The connector guesses per board: the status column named Status, Stage or Progress (else the first) is the status
  (labels Monday marks done have category `done`), the people column named Owner, Assignee or Person (else the first)
  the assignee, a timeline the start and due dates (a date column named Due or Deadline, else the first, the due date
  when it's empty), a numbers column named for an estimate or hours the estimate, another named for points, effort or
  size the points, and tags and dropdowns the labels. Other columns are fields by title.
- Column mapping: Describe lists each board's columns (`SourceDescription.Columns`) with the roles they can fill, the
  guess, every status column's labels, and `Ask` where two columns fit a role and neither is named for it. The owner's
  picks are `ImportScope.Columns` (board → role → column, "" for none), read through `ReadScope.Columns`; the wizard's
  Columns step (prototype 03) asks the open questions and Next waits for them, and the CLI takes
  `--column board:role=column` and refuses a read while a question is open. A column taken off a role becomes a field;
  the snapshot keeps only the picked status columns' labels and no field a column fills a role with.
- Updates and their replies are HTML comments; files are attachments, fetched through a fresh signed URL. The board's
  activity log gives status, assignee and name changes for the items read (Monday keeps the log for a limited time).
  Complexity and rate-limit errors wait their `retry_in_seconds`. Items get new numbers; the item URL is the alias.

- Every read lists the board's groups, so a group added later is there for its items. An item left out by the
  closed-items cutoff is left out with its subitems. An item with more than 100 updates has the rest paged in; a delta
  reads the activity log from the cursor.

Not done for Monday: the recorded fixtures and live run (a sandbox, a manual step); subitem boards keep the guess.
A GitHub board's number field is still picked by name. Known cost: a delta still reads every item on the board. The site page is in: `/switch/monday` and
`/da/skift/monday`.

**Sandbox (Monday)**: a free trial account with one board and a personal API token. Seed status, people, timeline, date,
numbers (an estimate and a budget), tags, dropdown and text columns, two groups, subitems, updates with replies, a file,
and some status changes in the activity log.

## Scope

### GitHub Issues

- Access: fine-grained PAT with Issues (read) and Metadata (read), plus organization Projects (read) when a
  Projects (v2) board is mapped. Fine-grained PATs can't read user-owned projects, so those need a classic PAT with
  `read:project`. GitHub Enterprise Server by base URL.
- Repository → project (owner picks the key); issue number kept (`#89` → `API-89`), `owner/repo#89` and the URL as
  aliases, so the Git integration ([product.md](../docs/product.md)) resolves old references. Pull requests are skipped.
- Issue types (org-level) → type map; sub-issues → hierarchy with fit; without types, top-level issues with
  sub-issues → Feature.
- Open/closed + `state_reason` (completed, not planned) → Todo / Done / Canceled; a Projects (v2) Status field, if
  the owner picks a project, refines states, its Iteration field → sprints and a number field → effort.
- Labels → labels; milestones with a due date → milestones; assignees (first one → assignee, others in the details block).
- Comments, timeline events (labelled, assigned, closed, reopened, milestoned) → changelog. Markdown already.
- Rate limits: primary and secondary limits, `Retry-After` and `x-ratelimit-reset`.

### Monday

- Access: personal API token, GraphQL API, complexity budget per minute.
- Board → project; groups → Epic, label or nothing (owner picks); items → Tasks; subitems → Tasks under their item
  (item promoted to Feature) or a Markdown checklist (owner picks).
- Columns are untyped to Kupro: the wizard maps them. Status column → states (hand mapping of its labels); people
  column → assignee; date or timeline column → start/due; numbers column → effort or points; tags and dropdowns →
  labels; everything else → details block.
- Updates and replies → comments; activity logs → changelog where retained by Monday.
- New numbers per item, with the Monday item URL as alias.

### YouTrack

- Access: permanent token; YouTrack Cloud (`*.youtrack.cloud`) and self-hosted share the REST API.
- Project short name kept as the key (`PROJ-123`).
- Fields are per-project custom fields: Type, State (resolved flag drives Done/Canceled by name), Priority, Assignee,
  Estimation (period → hours), Spent time (details block only), Due Date.
- Links: subtask → hierarchy with fit, depends on → blocks, duplicates and relates map directly.
- Agile board sprints → sprints. Tags → labels.
- Comments, attachments, and `/api/issues/{id}/activities` → changelog. Text is Markdown already.

### Site

- `kupro.dk/switch/<source>` page per connector (EN/DA).

## Acceptance criteria

- [ ] Recorded fixtures for each source import with no errors; plan and commit agree.
- [ ] GitHub: issue numbers kept, `owner/repo#89` resolves, PRs skipped, `not planned` → Canceled.
- [ ] Monday: column mapping drives states, dates and effort; subitem choice respected.
- [ ] YouTrack: keys kept, Estimation becomes hours, subtask trees fit ADR-008.
- [ ] One live run per source before marking Done, noted in the PR.

## Out of scope

- GitHub Discussions, pull requests, Projects (v2) views as anything but field sources.
- Monday dashboards, automations, docs. YouTrack Helpdesk and Knowledge Base.
