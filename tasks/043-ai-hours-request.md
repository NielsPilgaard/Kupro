---
title: 'Task 043: Ask for more AI hours during the beta'
description: >-
  A beta workspace whose AI hours are used up asks Kupro for more with one button, over web, CLI and MCP, and the
  request carries a snapshot of the month's usage. The operator grants extra hours for the rest of the month or
  declines, and the people who asked get an email. A usage report across beta workspaces gives the numbers for
  setting the price and the hours per seat. Implements "More hours on request" in ADR-013.
status: 'Todo'
phase: 1
depends_on: ['017', '040']
purpose: 'Implementation spec for task 043.'
---

# Task 043: Ask for more AI hours during the beta

## TL;DR

- **Why**: beta workspaces get 2 meeting hours per seat a month
  ([ADR-013](../docs/adr/ADR-013-seats-billing.md#meeting-agent-usage-decided-2026-10-15)). When they run out, the
  microphone stops until the 1st. During the beta we want to hear about it, so we can decide whether to give them
  more. How often teams run out, and how early in the month, is also the best evidence we have for the seat price and
  the hours per seat (ADR-013 OQ-4).
- **What**: an "Ask for more hours" button wherever the app says the hours are used up. Each request stores a usage
  snapshot. The operator gets a requests view where they grant extra hours for the month or decline, and the people
  who asked get an email. There is also a usage report across workspaces and months.
- **Where**: `Features/Beta/` (requests, grants, report) plus one change in `MeetingBudget`: the month's grants add
  to the budget. Only with `Beta:InviteOnly`; self-hosted Kupro never shows the button.
- **Not**: paid extra-hour packs (ADR-013 "Not now"), changing the hours per seat (configuration, the pricing skill),
  the trial allowance ([task 041](041-trial-lifecycle.md)).
- **First**: the owner picks a prototype and answers the open questions below. Then the build.

## Scope

### Asking

- **When it shows**: in the beta (`Beta:InviteOnly`), when the month's included hours are used up (`usage.spent` from
  the workspace budget, not the server-wide daily ceiling: that one is ours to fix, and it resets tomorrow).
  Not shown when the workspace's own AI key serves the capability ([ADR-022](../docs/adr/ADR-022-ai-providers-byok.md)),
  since that use costs Kupro nothing and has no limit.
- **Where it shows** (small additions to existing screens):
  - the meeting panel's "hours are used up" line;
  - the voice card's "AI hours are used up" message;
  - the usage card in Settings → AI.
- **Who**: any active human Owner or Member. Guests can't ask: they don't run meetings or voice. An agent can ask
  through MCP, and the request is recorded as coming from the person the agent acts for. Asking costs nothing and
  only notifies us.
- **One request per workspace per month**. When a second person asks, they are added to the open request; no new
  request is made. Everyone sees the state where the button was:
  - "Asked on 17 Dec by Mette. We'll reply by email."
  - "Kupro added 6 hours until 1 January."
  - "Kupro can't add hours this month: <reply>." The reply is the operator's own words.
  - After a grant is used up, the button shows again. The new ask reopens the same month's request, and the operator
    sees how much was granted before.
- **Optional input**: a note (500 characters). Further questions depend on the prototype pick (02 asks how many
  more hours would last the month and what they were for).
- **Snapshot** stored with the request, so the operator and the pricing report don't have to reconstruct it:
  - seats, hours included and hours granted earlier this month;
  - hours used, split into meetings and voice;
  - when the hours ran out (the 100 % warning's time, `Warned100At`);
  - meetings held this month.

  These are counts and numbers only. Like the rest of the backoffice, no issue, transcript or meeting content
  ([task 040](completed/040-launch-access.md) "Operator").

### Deciding (operator)

- `GET operator/hours-requests`: paged, newest first, filter by `open`, `granted` or `declined`. Each row has the
  workspace, the people who asked, the note, the snapshot and the workspace's last three months of usage.
- `POST operator/hours-requests/{id}/grant` `{ hours, note? }`: adds `hours` to that workspace's budget for the
  request's month. The dialog suggests half the monthly allowance; the operator can change it (whole hours, 1 to 100).
  Grants end with the month: the next month starts at the normal allowance.
- `POST operator/hours-requests/{id}/decline` `{ note }`: the note is the reply the customer sees, so it is required.
- Each is an `OperatorAction` (`grantHours`, `declineHours`) with the hours and the note.
- **Emails** (EN/DA, in each recipient's language, [ADR-011](../docs/adr/ADR-011-i18n.md)):
  - to `Beta:OperatorEmail` when a request opens or reopens, with the workspace and the snapshot. Without that
    setting, only a log line.
  - to everyone who asked, and to Owners and members with billing access, when it is granted or declined.
- A granted request that runs out again shows as `open` again, with the earlier grants listed.

### Usage report (for pricing)

- `GET operator/ai-usage?months=6`: one row per workspace per month, built from the `meeting_usage` rows kept for
  reporting (task 017) and the grants. Columns: seats, hours included, hours granted, hours used (meetings, voice),
  € Kupro paid, € on the workspace's own key (estimated at Kupro's rates), when it ran out, requests.
- A summary per month: workspaces, median and 90th-percentile hours per seat, the share that ran out, the median day
  of the month they ran out, Kupro's AI cost per seat against the seat price. These are the numbers the
  [pricing skill](../.claude/skills/pricing/SKILL.md) needs to set hours per seat and the price.
- CLI `kupro operator usage --months 6 [--csv]`. Web: a "Usage" view in `/operator` (prototype pick). MCP: the
  read-only `operator` tool gains `usage` and `hours-requests`.

### Budget

- `MeetingBudget.BudgetCentsAsync` adds the month's granted hours × `EuroPerHour` × 100. `MeetingUsageResponse`
  gains `hoursGranted`, and `hoursIncluded` stays the seat allowance. The UI then shows "12 h + 6 h from Kupro", and
  the 80 % and 100 % emails count against the total.
- A grant can be made after the 100 % email went out. The 100 % warning is then cleared, so a second run-out sends
  the email again and the request reopens.

### Surfaces ([ADR-001](../docs/adr/ADR-001-agent-parity.md))

| Operation | REST | CLI | MCP |
|---|---|---|---|
| Ask | `POST workspaces/{ws}/ai/hours-requests` `{ note? }` | `kupro ai request-hours [--note]` | `meeting action=request_hours` |
| See the state | `request` and `canRequest` on `usage` in `GET …/meeting-settings` and `GET …/ai` | `kupro ai status`, `kupro meeting settings` | `meeting action=usage` |
| List requests | `GET operator/hours-requests` | `kupro operator hours list` | `operator` (read) |
| Grant, decline | `POST operator/hours-requests/{id}/grant\|decline` | `kupro operator hours grant <id> --hours 6`, `… decline <id> --note` | opt-out: spends Kupro's money and emails people |
| Usage report | `GET operator/ai-usage` | `kupro operator usage` | `operator` (read) |

### Data

- `AiHoursRequest` (tenant-owned, [ADR-009](../docs/adr/ADR-009-multi-tenancy.md)): workspace, month, status, the
  people who asked (member and time), note, snapshot, decisions (grants with hours, operator and time; a decline with
  its note). Unique on (workspace, month). One migration.
- Deleted with the workspace. The privacy policy's retention table gains a row (who asked, the note, usage numbers;
  kept while the workspace exists). The owner reviews the wording.

## Open questions (the owner, before the build)

- **OQ-1**: Which prototype. [`prototypes/ai-hours/pick.html`](../prototypes/ai-hours/pick.html) shows the three
  directions side by side, split into three choices that can be mixed: how a tester asks (01 One click, 02 Short
  form, 03 Usage first), how the operator decides (table, one-click grant, queue) and the usage view (table, table
  with the form's answers, chart). Recommended: tester 01, operator 03, usage 03. The page copies the pick and
  OQ-2 to OQ-4 as one line to paste here.
- **OQ-2**: Who may ask. Proposed: any Owner or Member, because the person who hits the limit is often in a meeting.
  The alternative is only people with billing access, as for the AI key.
- **OQ-3**: Show the button from 80 % too, so a team can ask before a meeting stops? Proposed: no. Only "used up",
  which is the signal we want to count.
- **OQ-4**: Grant the first request per workspace automatically (say +50 %) and review only repeats? Proposed: no.
  During the beta every request is read by a person.

## Acceptance

- [ ] The prototype pick and OQ-2 to OQ-4 are recorded here before any `web/` code.
- [ ] Without `Beta:InviteOnly`, `canRequest` is false and asking returns 404 (self-hosted is unchanged).
- [ ] Asking before the hours are used up, or when the workspace's own key serves the capability, returns 409
      `hours_not_used_up`. A guest gets 403.
- [ ] A second ask in the same month adds the person to the open request. A parallel test shows one request.
- [ ] A grant raises the budget at once: the microphone works again and the next 100 % warning counts the total.
      The grant ends on the 1st (time-provider test).
- [ ] Decline needs a note. Grant and decline each leave an `OperatorAction`, and the people who asked, the Owners and
      members with billing access get the email once.
- [ ] The operator email goes to `Beta:OperatorEmail` on open and reopen. Without the setting, there is only a log line.
- [ ] Operator endpoints return 403 for non-operators and for every API token. No response contains workspace
      content (DTO shape test).
- [ ] The usage report matches the ledger for a seeded set of workspaces and months.
- [ ] Parity test passes; the grant and decline opt-outs are recorded.
- [ ] Web: the button and its states in the meeting panel, the voice card and Settings → AI; the operator views, built
      to the pick. EN and DA. E2E: run out, ask, the operator grants, the microphone works.
- [ ] Deploy runbook: `BETA_OPERATOR_EMAIL`. Privacy policy row reviewed by the owner.
