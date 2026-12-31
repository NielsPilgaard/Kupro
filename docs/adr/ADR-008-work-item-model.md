---
title: 'ADR-008: Work Item Model'
status: 'Accepted'
date: '2026-10-03'
authors: 'Niels'
tags: ['domain', 'issues', 'sprints', 'planning']
supersedes: ''
superseded_by: ''
description: >-
  Defines issues: fixed types (Epic, Feature, Task) with a strict hierarchy, a fixed workflow, effort in hours,
  dates, relations and per-project sprints, plus planning data (milestones, project capacity). Bug is a label; only
  people can be assignees. Decisions on an issue: agents propose, people decide. Reviews of a description: findings that are
  comments. What deleting an issue takes, what blocks it and who may. No custom fields or workflows in v1.
---

# ADR-008: Work Item Model

## TL;DR

- Workspace → Projects → Issues. Issue key `PROJ-123`.
- Types: **Epic → Feature → Task** (strict parent/child). Types are filterable and searchable. Parents are optional;
  two levels (Epic → Task) is fully supported. Projects are not epics.
- Fixed workflow: Backlog, Todo, In Progress, In Review, Done, Canceled.
- Effort in **hours**, on every type. Bug = label on Task. Only people can be assignees.
- Sprints per project, issue in ≤ 1 sprint.
- Relations: blocks / blocked by, relates to, duplicates.
- Planning: milestones (dated markers) and project capacity (people per project, from a month onward).
- Every change to a description gets a new version, so a writer can't overwrite one they haven't seen.
- Decisions are records on an issue: options, a proposal, an outcome. Agents propose, only people decide.
- A review is a record about one version of a description. Its findings are comments, open until somebody resolves them.
- Deleting an issue is permanent and takes its sub-issues. Time or a closed sprint blocks it; Canceled is the normal way
  to drop work.

## Status

**Accepted** — OQ-1 to OQ-4 resolved 2026-10-03; OQ-3 reversed 2026-10-31.

## Context

Simplicity is a top principle, but the delivery plan ([delivery-plan.md](../delivery-plan.md)) needs effort, dates and
dependencies to be first-class. Types make top-level work (epics) easy to find.

## Decision

### Issue fields

| Field | Notes |
|---|---|
| key, title, description | Description is Markdown with images and links |
| type | Epic / Feature / Task |
| parent | Epic ← Feature ← Task; Task may also sit directly under Epic. Every parent is optional (see Using the types) |
| state | Fixed workflow above |
| assignee | Single human member. The assignee answers for the work; agents act on issues but are never assignees |
| priority | None, Low, Medium, High, Urgent |
| labels | Workspace-level; `bug` is a built-in label |
| effort | Hours (decimal), any type. Epics/features hold their own top-down estimate and show child roll-up beside it |
| start date, due date | Drive the delivery plan |
| sprint | Optional |
| relations | blocks, relates, duplicates |
| comments, attachments, activity | Activity log is append-only, includes actor (human/agent), and goes only with its issue |

### Using the types

- **Epic**: a theme of a quarter or more. **Feature**: ships within weeks, a bar on the delivery plan. **Task**: the
  work. The create dialog shows the line for the chosen type.
- Every parent is optional, and two levels (**Epic → Task**) is a fully supported way to work: a team that never
  creates a Feature needs no setting, and the delivery plan shows its epics as bars.
- New issues default to Task, so filing work never asks for a type. The type can change later (a task that grows
  becomes a Feature); the change is checked against the parent and children.
- Projects are not epics. A project is long-lived and owns the key, sprints, capacity and members; time-boxed
  deliverables are epics (Linear projects import as epics, [ADR-019](ADR-019-import.md)).

### Description versions

A description is often the spec an agent builds from, so it must be clear what changed and nobody's edit may be lost
([task 091](../../tasks/091-reviewable-specs.md)).

- **Only the description counts.** Moving a card or changing a field keeps the version, so neither outdates a review.
- **`ifVersion` on an update** names the version the writer read. If the text has moved on, the answer is
  `409 description_changed` with the current version and a diff, or the whole current text when the version read wasn't
  kept (two sessions of one person within minutes). Without it the last write wins, as before; the web app always sends
  it, and the skill and the tool descriptions tell agents to.
- **What is kept**: the text of a version that is replaced, with who wrote it, when and from where. Except when the same
  person rewrites it on the same surface within ten minutes: that text is dropped to save space, unless it
  was reviewed. Its number stays used, and asking for it gives the next one kept.
- **Part of a text**: `descriptionEdits` replaces passages that occur exactly once, so a one-line fix costs one line.
- Versions go with their issue, and are in the export and the import of one. A text from before versions (2026-12) has
  no writer.
- Removing something from a description leaves it in the old version. Only deleting the issue removes it everywhere.

### Decisions

A builder acts on "decided", so that word must be trustworthy ([task 091](../../tasks/091-reviewable-specs.md) D1, D2, D4).

- **A record, not text**: a question, why it matters, two to ten options with what each gives and costs, a proposal with
  its reason, and maybe code references and what would change the answer. Numbered `D1` per issue, never reused, cited as
  `KUP-12 D1`. A decision can't be deleted on its own; decide a mistaken one in words, or replace it.
- **Only a person decides or reopens.** An agent member proposes and gets `decision_not_human` for the rest. On a decided
  one it can change the code references and nothing else. An agent signed in as a person records what that person said;
  the outcome keeps the surface ("via MCP"). Guests read.
- **An outcome belongs to its options.** A new question or new options reopen a decided one and give it a new `version`;
  `ifVersion` refuses an outcome for options the person didn't see. Outcomes from before a reopening are kept.
- **Open, decided, replaced** follow from the outcomes and aren't stored. A decision that `replaces` another does so once it
  is decided, and stops when it is reopened or its issue is deleted. So a proposal can't overturn anything.
- **Nothing is blocked.** An issue shows its open decisions, and starting work through MCP or the CLI (`issue update`, `issue move`) says how many there are.
- **Code references** hold the remote's web address, without credentials, a full commit hash, a path and lines. Kupro never
  reads or stores the code. It links to GitHub and GitLab, also self-managed ones on a `github.` or `gitlab.` host.
- Decisions go with their issue, and are in search, the export and the import of one.

### Reviews

A spec needs a review like code gets one, and the person's own agent does it, since it has the code. Kupro only holds
what it found ([task 091](../../tasks/091-reviewable-specs.md) D3, D4).

- **A record, with comments for findings.** A review says who read which version and what they made of it. It has up to
  50 findings, handed in with it, all or nothing. A finding is a comment, so people discuss an issue in one place. It can
  quote the text, name a decision, point at code and be blocking.
- **What was handed in stays.** Nobody changes or deletes a review or its findings, not even the reviewer. "Reviewed at
  version 4" has to be as trustworthy as "decided". A finding that was wrong is resolved with a reply.
- **A quote must be in that version**, or in the decision the finding names; otherwise the review is refused with the
  finding's index. This catches made-up findings. Spaces and line breaks don't count, since text gets rewrapped. When the
  version's text wasn't kept, the next one kept is used.
- **Outdated isn't resolved.** A finding whose quote is gone from today's text says so and stays open.
- **Anyone who can comment can review**, guests and agents included. Members and agents resolve and reopen, with an
  optional reply.
- **No verdict and no approval.** The issue shows which version was reviewed last and what is unresolved. Starting work
  says how many blocking findings there are, as with open decisions.
- **Outsiders' text is marked** in the document a reviewer reads, and fenced so it can't pose as the rest of it.
- Reviews go with their issue, are counted in the check before deleting it, and are in the export and the import of one.

### Deleting an issue

For typos, duplicates and test issues. Work that was real is set to Canceled, which keeps its history.

- **Permanent, no trash.** A trash needs a filter on every query, a restore flow and a retention job, and Canceled
  already covers "we may want this back".
- **What goes**: the issue, everything under it, and their comments, files, relations, activity and sprint ledger rows,
  all or nothing. Old versions of the description and its decisions go too. The caller has to ask for the sub-issues explicitly, and can
  name the set they were shown, so one added since isn't lost unseen. An image pasted before the issue was saved belongs
  to no issue: it goes too when the text's author uploaded it and nothing else shows it. A feedback report's raw copy
  goes with its issue ([task 047](../../tasks/047-feedback-widget.md)).
- **What blocks it**, on the issue or anything under it: time that is or was logged
  ([ADR-021](ADR-021-time-registration.md)), and a place in a closed sprint's report
  ([ADR-020](ADR-020-sprint-close-burndown.md)).
- **Who may**: Members what they created, Owners anything, Guests nothing. "Created" includes issues made by an agent
  acting for the member. An issue the meeting agent made is created by whoever started the meeting. An agent deletes only
  what it created itself, also when it acts for an Owner. The rule holds for every sub-issue.
- **What stays**: the key, who deleted it, when and from where; never the title or text, which may be why it was
  deleted. The key then answers "deleted by Anna", and its number is never used again. After a feedback reporter's last
  report, a hash of their address, whether they confirmed it and whether they stopped the emails: without it they would be
  asked again, or emailed after a stop. The hash is still personal data, since a guessed address can be checked against it.
- Undoing a meeting's new issue deletes it if nobody has worked on it since, and cancels it otherwise. The meeting keeps
  its proposal, title included, like one that was rejected.

### Sprints

Per project, fixed start/end, one active at a time. Sprint view = board filtered by sprint. Closing, carry-over and
burndown: [ADR-020](ADR-020-sprint-close-burndown.md).

### Planning

Data the [delivery plan](../delivery-plan.md) needs beyond issues. Kept deliberately small.

| Entity | Fields | Notes |
|---|---|---|
| Milestone | name, date, project (optional) | No project = workspace-wide |
| Project capacity | project, from month, people | Step function: "3 from Jan 2027, 5 from Jul 2027". Latest entry ≤ month applies |
| Project hour budget | hours, from day, to day | Optional, at most one per project: "11,000 hours, 2027 to 2031". Both days or neither |
| Workspace setting | hours per person per week | Default 37 (Danish full-time). Lower it to account for meetings and vacation |

Supply per month = people × hours per week × weeks in month. No per-person capacity, absence or holidays in v1.

Canceled work's estimate counts nowhere: not in demand, a budget's planned hours, a sprint's hours or the sum of an issue's
sub-issues. Time already logged on it stays logged and counts on the budget.

An hour budget caps nothing: work can be planned and logged past it, and the plan shows by how much. It is compared with:

- **Planned**: the estimates on the project's issues, whatever their dates, counted as the plan counts demand. Tasks
  without a parent are in.
- **Logged**: everyone's time in the budget's period. Only Owners see it ([ADR-021](ADR-021-time-registration.md)).
- **Even pace**: the budget's share for the days of the period so far. Only with a period.

## Resolved questions

- **OQ-1**: Effort unit → **hours**. One unit across all types, so sprint load and delivery plan demand use the same
  number. Plan UI may display large totals as people per month — display only.
- **OQ-2**: Bug → **label on Task**, not a type.
- **OQ-3**: Agents as assignees → **no** (reversed 2026-10-31; was yes). Assignee means responsibility, and an agent
  can't hold that. Agents still create and change issues as members of kind `agent`; the activity log attributes it.
  The API rejects an agent assignee with `assignee_not_human`; existing agent assignees were cleared.
- **OQ-4**: Sprints → **per project** in v1.

## Consequences

### Positive

- **POS-001**: Agents can rely on fixed types and states — no per-workspace discovery needed.

### Negative

- **NEG-001**: Teams with exotic workflows won't fit. Accepted cost of simplicity.

## Alternatives Considered

### Single issue type with free hierarchy

- **ALT-001**: **Rejection Reason**: Owner wants top-level work (epics) searchable by type.

## Related Decisions

- [ADR-009](ADR-009-multi-tenancy.md) — every entity carries `workspace_id`
- [ADR-013](ADR-013-seats-billing.md) — whether agent members count as seats
- [ADR-019](ADR-019-import.md) — how imports from deeper or looser models fit this one
- [ADR-020](ADR-020-sprint-close-burndown.md) — sprint close outcomes, split carry-over, burndown
- [ADR-021](ADR-021-time-registration.md) — time logged on issues; effort stays the estimate; Done and Canceled lock entries
