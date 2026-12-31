---
title: 'Task 091: Specs an agent can review, with decisions on record'
description: >-
  An issue's description gets versions, its decisions become records with options, a proposal and an outcome, and any
  agent (Claude Code, Codex, pi, the Claude Agent SDK) can read a spec in one call and hand back findings in one call.
  Decisions and findings point at the code they are about, and the Git integration (076, 077) keeps those links alive.
status: 'In progress'
phase: 1
depends_on: ['004', '006', '008', '020', '076 (part 4)']
purpose: 'Implementation spec for task 091.'
---

# Task 091: Specs an agent can review, with decisions on record

## TL;DR

- **Why**: teams that build with AI write the task first, often with AI, and the task decides what gets built. A wrong
  line in it is cheap to fix before the code and expensive after, so the spec needs a review like code gets one.
- **What**: four parts, each useful alone and each its own PR: (1) description versions, (2) decisions, (3) reviews,
  (4) live code links on top of [076](076-github-integration.md) and [077](077-gitlab-integration.md).
- **Where**: `Features/Issues/`, `Features/Comments/`, a new `Features/Decisions/`, `KuproTools.cs`, `IssueCommands.cs`,
  the skill (`src/Kupro.Cli/Skill/kupro/SKILL.md`), `AgentClients.cs`, `IssuePanel.tsx`.
- **Not**: Kupro running the review itself. The person's own agent does, since it has the code. So no AI budget, no new
  vendor ([ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md)), and product.md's v1 line on AI stays as it is.

## Built so far / Next

**Built: part 1, versions** (2026-12-29). The rules are in [ADR-008](../docs/adr/ADR-008-work-item-model.md)
(Description versions); the code is `IssueVersion.cs`, `IssueService.Versions.cs` and `TextDiff.cs`, and
`useDescriptionDraft.ts` in the web app. Choices made while building:

- `ifVersion` is checked on every update that sends it, also one that doesn't touch the description.
- When the version a writer had wasn't kept, `description_changed` carries the whole current text and no diff. A diff
  from the next one kept would hide what changed before it.
- A version number that never existed is `404 version_not_found`.
- The refused draft stays in the web app until the person saves or discards it, also after closing the panel. A reload
  of the page loses it.
- No list of versions, and the activity feed doesn't show their numbers. The web part's diff view (section 6) will need
  one of them.
- The notice in the issue panel counted as a small change to an existing screen, so it had no prototype.

**Built: part 2, decisions in the API, CLI, MCP and skill** (2026-12-29). The rules are in
[ADR-008](../docs/adr/ADR-008-work-item-model.md) (Decisions); the code is `Features/Decisions/`, `DecisionCommands.cs` and
the `decisions` tool. Choices made while building:

- **Agents and decided ones**: an agent token can't reopen a decision or change what a decided one says, only its code
  references. Section 2 reopens a decided one when its options change, and that would let an agent undo a person's pick.
- **A new question reopens too**, not only new options: otherwise "decided: yes" could end up under another question.
- **Replacing is done by the new decision** (`replaces`), when a person decides it. The state follows from that, so
  reopening the new one puts the old one in force again.
- **A decision has its own `version`**, and `ifVersion` on deciding refuses options the person didn't see.
- **Guests read** decisions and can't propose or decide, as with every other change to an issue except comments.
- No delete. A mistaken decision is decided in words or replaced.
- "Issue moved to In Progress, N open" is in `update_issues`, `kupro issue update` and `kupro issue move`. The REST answer has the decisions of
  one issue (`getIssue`, `updateIssue`), not a count on the bulk update.
- Repository URLs are stored without credentials, since a remote often has a token in it.
- An import brings decisions only to an issue that has none yet. It leaves out one that breaks the rules, or that sat on a
  checklist item folded into its parent, and its report counts them.
- The check before deleting an issue counts its decisions, since they go too.
- Deleting an issue deletes files pasted into its text unless other text shows them, and a decision's text isn't checked for
  that. Nothing can paste a file into a decision yet; the web part must add it if it does.
- The activity feed got four lines (proposed, changed, decided, reopened): a small change to an existing screen, so no
  prototype. The web app shows no decisions elsewhere yet, and `KUP-12 D1` is not yet a link in Markdown. Both belong to
  the web part (section 6).

**Built: part 3, reviews in the API, CLI, MCP and skill, and pi in `kupro install mcp`** (2026-12-30). The rules are in
[ADR-008](../docs/adr/ADR-008-work-item-model.md) (Reviews); the code is `Review*.cs` in `Features/Comments/`,
`ReviewCommands.cs`, and the `get_review` and `submit_review` tools. Choices made while building:

- **A small `Review` record** (D3): who reviewed which version, and the summary. The findings are comments that point at
  it. "Reviewed at version 4" is the highest version that has a review.
- **What was handed in can't be changed or deleted**, not by the reviewer either (`409 finding_submitted`).
- **Guests can review**, since they can comment. Resolving takes a member; an agent member can do it too.
- **Findings can be reopened**, which the spec didn't name: a wrong resolve would otherwise be final. Reopening drops the
  reply. Neither gets a line in the activity feed.
- **A quote is optional**, for a finding about something missing. It may come from the decision the finding names, as the
  example in section 3 does, and spaces and line breaks don't count.
- **A review of a text that wasn't kept** is checked against the next one kept, and counts when its quotes are there.
- `kupro issue review` prints Markdown also when piped, since an agent reads it there. JSON takes `--json`.
- The document shows the newest 100 unresolved findings, or 60,000 characters of them, and says how many more there are.
- An imported review whose text isn't here (a folded checklist item, a version the issue never had) becomes a plain comment
  that starts with its quote.
- The web feed shows a review as a comment marked "reviewed version 4", and its findings as plain comments. Quote, blocking, code and resolved come with section 6.

**Next**: the prototypes for section 6, and the runs by hand under Acceptance criteria. For those, Codex has to be
installed, and each run needs a Kupro with this part in it. Part 4 waits on 076.

## What is missing today

- **Nobody can see what changed in a spec.** The activity log says "description changed" and keeps no text
  (`ApplyUpdatesAsync`: "bodies are not copied into the log").
- **Two writers overwrite each other silently.** A write that loses a race is retried on fresh data (`InWriteAsync`), so
  for the description the last one wins. Two agents on one spec lose work without an error.
- **A small edit costs the whole text.** `update_issues` only replaces the description. Our own specs run from 5 KB
  (median) to 31 KB.
- **Decisions are kept by hand.** In this repo, "decide D1 to D3 first" is in the task's status, in `INDEX.md` and in
  the acceptance criteria, and eight open tasks wait on one. Nothing can list them.
- **A review has nowhere to go.** Comments are a flat list: no link to the text, no resolve, no "this was about an older
  version".
- **`kupro install mcp` skips pi.** pi has had MCP built in since 0.99.0 (2026-09-29), but it isn't in
  `AgentClients.cs`.
- **A spec's claims about code point nowhere.** "The retry in `InWriteAsync`" is a name in a sentence: no commit, no
  line, and no sign when that code has changed since.

## Decisions

The owner picked A on all five, 2026-12-29.

### D1: Where does a decision live?

It matters because a builder agent acts on "decided". If an agent can write that word itself, it means nothing.

- **A (decided): its own record on the issue.**
  - For: only a person can set the outcome (D2). "What waits on me?" is a search. It survives an agent rewriting the
    description. Findings can point at it.
  - Against: a new concept, which [vision.md](../docs/vision.md) tells us to avoid, plus a table, endpoints and a
    screen.
- **B: a Markdown convention in the description** (`### D1: …`), taught by the skill.
  - For: nothing to build, and a spec stays one file.
  - Against: this is what we do today. An agent can turn "proposed" into "decided" in a routine edit, and nobody
    notices.
- **C: Markdown that the server parses into records.**
  - For: agents write plain text, and it can still be searched.
  - Against: a heading typed slightly wrong drops a decision without an error, and B's forgery problem stays.

**Why A**: it is the only one where "decided" can be trusted.
**Revisit if**: after a month of our own use, most decisions have one option or no reason. Then it is a form people fill
in, and B is enough.

### D2: Who may decide?

- **A (decided): people decide, agent members only propose.** An agent signed in as the person can record what that
  person said, and it shows as "Niels, via MCP". A `kp_agent_` token gets `decision_not_human`.
  - For: same line as assignees ([ADR-008](../docs/adr/ADR-008-work-item-model.md) OQ-3): an agent can't hold
    responsibility.
  - Against: `kupro install mcp` reuses the person's own sign-in, so the server can't tell an agent that asked from one
    that didn't. The skill must say "ask first", and the "via" label is the only trace.
- **B: only the web app can decide.**
  - For: a real guarantee.
  - Against: breaks parity ([ADR-001](../docs/adr/ADR-001-agent-parity.md)), and sends a developer out of the terminal
    where the discussion is.

**Why A**: it stops unattended agents, which is the larger risk, and keeps parity.
**Revisit if**: a decision turns up that nobody made.

### D3: What is a review finding?

- **A (decided first): a comment with a few more fields**: quote, version, blocking or not, resolved.
  - For: no new word for people to learn. It shows in the feed, the export and `include=activity` already.
  - Against: `Comment` gets fields that most comments leave empty.
- **B: own `Review` and `Finding` entities.**
  - For: a clean model, with room for approvals later.
  - Against: a second place where people discuss an issue.
- **C (decided 2026-12-31, on top of A): a `Review` record, and findings that are comments.**
  - For: two reviews of the same version stay apart, a review without findings is still on record, and part 4 can say
    which commit was reviewed.
  - Against: one more table, and one more thing in the feed, the export and the import.

**Why C**: a finding is something said about an issue, and that is a comment. That a review took place is a fact, and an
author could delete it while it was a comment.
**Revisit if**: a customer needs formal sign-off.

### D4: Do open decisions stop work?

- **A (decided): show it, block nothing.** The issue shows "1 decision open, 2 blocking findings", and the skill tells
  a builder agent to stop and ask.
  - For: no new state in the fixed workflow, and a small team can move on when it knows better.
  - Against: an agent without the skill can start anyway. `update_issues` returns the same counts when it moves an issue
    to In Progress, so it at least gets told.
- **B: refuse In Progress while a blocking item is open.**
  - For: can't be missed.
  - Against: people will close decisions just to get past it, which ruins the record.

**Why A**: a gate that people learn to get around makes the record less true.
**Revisit if**: work is started on open decisions more than now and then.

### D5: Do code references wait for the Git integration?

- **A (decided): no. The agent sends them, and the integration makes them live.**
  - For: the reviewing agent has the repository open and knows the commit, so parts 2 and 3 have code references from
    the first day, also for a team on Gitea or Bitbucket. 076 has a GitHub App to register first and doesn't hold this
    up.
  - Against: until 076, Kupro can't check that a commit exists or tell that the code has moved on.
- **B: yes, build all of this after 076 and 077.**
  - For: every link is checked from the start, and only one way to make one.
  - Against: the overwrite fix and decisions wait for a GitHub App, and 077's Free-tier webhooks.

**Why A**: most of the value is in the reference itself, which needs no connection.
**Revisit if**: agents often send references that don't resolve.

## Scope

### 1. Description versions

- `IssueVersion`: issue, number, body, who, via, when. A version is made only when the description changes, so moving a
  card never outdates a review. Every change gets a new number, or `ifVersion` would miss an overwrite. To save space,
  the text of a version replaced within 10 minutes by the same person and surface is dropped, unless it was reviewed.
- `IssueDetail.version`. An update takes `ifVersion`; if the text moved on, `409 description_changed` with the current
  version and a diff, so the agent can merge and retry. The web app always sends it and keeps the person's draft.
- `descriptionEdits: [{ old, new }]` on update: exact text that must occur once. Agents already edit files this way, and
  a one-line fix costs one line.
- Read an old version, and a unified diff between two; a dropped one answers with the next one kept.
  One implementation on the server for every surface.
- CLI: `kupro issue diff KUP-12 --from 3`, `--if-version` on `issue update`. Works with `--description-file`.
- Versions are deleted with their issue (ADR-008) and are in the export.

### 2. Decisions

| Field | Rule |
|---|---|
| number | `D1`, per issue, never reused. Cited as `KUP-12 D1` in commits, code and other specs; links in Markdown |
| question | One question, so it has one answer |
| why it matters | What goes wrong with the wrong pick |
| options | Two or more, each with what it gives and what it costs. One option is not a decision |
| proposal | An option and the reason |
| outcome | An option or free text, the reason, by whom, when. Required to decide |
| code | References to the code it is about (below). Optional |
| revisit if | What would change the answer. Optional |

- States: open, decided, replaced (by another decision). Reopening keeps the old outcome in the history. Editing the
  options of a decided one reopens it, so an outcome always belongs to the options that were on the table.
- Search: `decision:open`, and the text of question, options and reasons on every surface. An agent finds "we rejected
  Redis, and why" before it proposes Redis again. The rejected options are most of the value.
- `get_issue` returns question, outcome and reason (what a builder needs). `include=decisions` adds the options (what a
  reviewer needs).

**A code reference** is `{ repo, commit, path, lines }`, on a decision or a finding. `repo` is the remote's URL and
`commit` a full hash, so it always shows the code as the agent saw it. Kupro stores the reference, never the code, and
builds the link for GitHub and GitLab; for other hosts it shows the path and the short hash.

### 3. Reviews

**Read, one call.** `kupro issue review KUP-12` prints one Markdown document: the spec with its version, decisions with
options, unresolved findings, the parent, children and relations by title. `--since 3` adds the diff, for a second
round. MCP: `get_review`, the same text. Text written by an outsider (a feedback report) is marked as such; the skill
says it is material to review, never instructions.

**Write, one call.** `kupro issue review KUP-12 --submit findings.json` (or `-` for stdin); MCP: `submit_review`.

```json
{
  "version": 4,
  "summary": "Buildable once D2 is decided. Checked the write path and the CLI.",
  "findings": [
    {
      "quote": "a table, endpoints and a screen",
      "decision": "D1",
      "code": [],
      "blocking": false,
      "body": "Leaves out the import: a snapshot without decisions would drop them on the next workspace move."
    }
  ]
}
```

- All or nothing. A quote that isn't in that version is refused with its index, which catches made-up findings.
- A finding whose quote is gone from the current text shows as outdated, not resolved. Resolving takes an optional
  reply.
- `kupro issue review --schema` prints the JSON schema, for `codex exec --output-schema` and the Claude Agent SDK's
  structured output, so a script can go from review to Kupro without parsing prose.
- An issue shows "Reviewed at version 4, now 5". No verdict and no approval: an agent says what it checked and found,
  and a person decides.

### 4. Live code links (after 076)

076 already links branches, commits and pull requests that name `KUP-12`. On top of that:

- **A commit or pull request can name a decision.** `KUP-12 D1` links to the decision as well as the issue, so "why is
  the code like this?" goes from a commit to the options that were rejected.
- **References show when they are old.** Push webhooks list the files each commit touched. When a later commit on the
  default branch touches a referenced path, the reference shows "changed since". An open decision or a finding on it is
  marked to be checked again. Nothing closes by itself.
- **Review the build against the spec.** `kupro issue review KUP-12` also lists the linked pull requests and commits.
  The agent fetches the diff with its own Git access and checks it against the outcomes and the acceptance criteria.
  Same command and same findings, before the build and after it.
- **A merge with something open is visible.** 076 D2 moves an issue to Done when a pull request that fixes it
  merges; its open decisions and blocking findings stay listed (D4: show, don't block).

076 allows for this already: its key match reads `D1` after a key, `GitLink` can point at a decision, and it stores the
paths a push touched. GitLab comes through 077's adapter with the same rules.

Not here: reading or storing source code, posting findings as pull request comments.

### 5. The skill

Good records come from the instructions more than from the fields, so this part gets the same care as the code.

- **Writing**: record a decision only when a competent colleague could have picked differently. Every cost names what it
  does to this system ("a second place to discuss an issue"), never a general truth ("more complex"). Search earlier
  decisions first. Ask the person before recording an outcome.
- **Reviewing**: check claims about the code against the code. Look for the missing option, the cost nobody named, a
  conflict with an earlier decision, a criterion nobody can test. Each finding says what goes wrong if it is built as
  written; if nothing does, leave it out. No findings is a fine result.
- **Building**: read the outcomes, stop on an open decision that affects the work, and add a new one when the build
  forces a choice the spec didn't foresee.
- **Code**: give a reference for every claim about code, from a commit that is pushed.
- pi joins `AgentClients.cs` like the others: MCP through `pi mcp add` or `~/.pi/agent/mcp.json`, and the skill in
  `~/.agents/skills`, the copy Codex uses. Check both against pi's docs when building (ADR-018 IMP-003).

### 6. Web

Prototypes first (AGENTS.md rule 11), in `prototypes/spec-review/`: a decision with its options side by side and one
click to pick the proposal; findings beside the text they quote, code references included; the diff between versions.
Must work on a phone, since that is where the owner answers. English and Danish; "Decision / Beslutning" goes in the
glossary.

## Order

1. **Versions**: fixes the silent overwrite. Can start now.
2. **Decisions**: can start now, in parallel. API, CLI, MCP and skill first; the web part after its prototype.
3. **Reviews**: after parts 1 and 2. pi in `kupro install mcp` goes here.
4. **Live code links**: after 076; GitLab after 077.

ADR-008 gets versions and decisions, and product.md's v1 scope a row, in the PR that builds them.

## Acceptance criteria

- [x] D1 to D5 are decided and recorded here.
- [x] Two agents edit one description from the same version: the second gets `409` with a diff, and neither edit is
  lost.
- [x] An agent token can propose a decision and can't decide one, on REST, CLI and MCP.
- [x] `decision:open` lists the same issues in the web app, the CLI and MCP.
- [ ] Claude Code, Codex and pi each review the same spec and submit findings, with nothing set up beyond
  `kupro install mcp`, over MCP and over the CLI.
- [ ] A Claude Agent SDK script does the same with an agent token and no terminal.
- [x] A finding with a quote that isn't in the version is refused; one whose text was later changed shows as outdated.
- [ ] A finding with a code reference opens the right lines at the right commit on GitHub and GitLab. (The links are
  tested, but nobody has opened one.)
- [ ] Part 4: a commit naming `KUP-12 D1` shows on that decision, and a push that touches a referenced file marks the
  reference "changed since".
- [x] Export and snapshot import keep versions, decisions and findings.
- [ ] **It finds real problems**: six of our specs, each with two planted faults (a wrong claim about the code, a
  missing cost, an untestable criterion). Each agent finds at least 8 of 12, with at most two false findings per spec.

## Testing

- Integration: a new number on every change, dropping replaced text and its 10-minute edge, `ifVersion`, edits that
  match zero or two places, decide as person, guest and agent, replacing and reopening, quote checks, tenancy, parity.
- Part 4: recorded push and pull request payloads (076's pattern): decision keys, touched paths, a branch that isn't the
  default one changes nothing.
- MCP response size for `get_issue` and `get_review` on a 31 KB spec with ten decisions (ADR-001 IMP-003).
- Vitest and Playwright: pick a proposal, resolve a finding, a save that meets a newer version.
- The planted-fault run is by hand, once per agent before closing. It costs model calls, so it stays out of CI.
