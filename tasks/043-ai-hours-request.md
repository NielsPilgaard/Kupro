---
title: 'Task 043: Ask for more AI hours during the beta'
description: >-
  A beta workspace that has used 80 % of its AI hours asks Kupro for more with one click, over web, CLI and MCP,
  and the request carries a snapshot of the month's usage. A workspace's first request is granted at once (+50 %);
  the operator works later ones in a queue, granting extra hours for the rest of the month or declining, and the
  people who asked get an email. A usage report across beta workspaces gives the numbers for
  setting the price and the hours per seat. Implements "More hours on request" in ADR-013.
status: 'In progress'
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
- **What**: an "Ask Kupro for more hours" button from 80 % used. Each request stores a usage snapshot. A workspace's
  first request is granted at once with half its monthly allowance; the operator reviews later ones in a queue and
  grants extra hours for the month or declines. The people who asked get an email. A usage chart across workspaces
  and months shows whether 2 hours per seat is right.
- **Where**: `Features/Beta/` (requests, grants, report) plus one change in `MeetingBudget`: the month's grants add
  to the budget. Only with `Beta:InviteOnly`; self-hosted Kupro never shows the button.
- **Not**: paid extra-hour packs (ADR-013 "Not now"), changing the hours per seat (configuration, the pricing skill),
  the trial allowance ([task 041](041-trial-lifecycle.md)).
- **Picked** (2026-12-04): tester 01 One click, operator 03 Queue, usage 03 Chart
  ([`prototypes/ai-hours/`](../prototypes/ai-hours/pick.html)). Any Owner or Member may ask; the button shows from
  80 %; the first request is granted automatically with +50 %. Runner-up for the tester: 02 Short form.

## Scope

### Asking

- **When it shows**: in the beta (`Beta:InviteOnly`), from 80 % of the month's hours used (included plus granted),
  the same point as the 80 % email. Hitting the server-wide daily ceiling doesn't count: that one is ours to fix, and
  it resets tomorrow.
  Not shown when the workspace's own AI key serves the capability ([ADR-022](../docs/adr/ADR-022-ai-providers-byok.md)),
  since that use costs Kupro nothing and has no limit.
- **Where it shows** (small additions to existing screens, prototype 01 One click):
  - the meeting panel: on the usage line from 80 %, in the "hours are used up" message at 100 %;
  - the voice card's "AI hours are used up" message;
  - the usage card in Settings → AI, from 80 %.

  One click sends the request. A note (500 characters, optional) can be added after, in the same place.
- **Who**: any active human Owner or Member. Guests can't ask: they don't run meetings or voice. An agent can ask
  through MCP, and the request is recorded as coming from the person the agent acts for. Asking costs nothing and
  only notifies us.
- **One request per workspace per month**. When a second person asks, they are added to the open request; no new
  request is made. Everyone sees the state where the button was:
  - "Asked on 17 Dec by Mette. We'll reply by email."
  - "Kupro added 6 hours until 1 January."
  - "Kupro can't add hours this month: <reply>." The reply is the operator's own words.
  - Once the hours with a grant reach 80 % again, the button shows again. The new ask reopens the same month's
    request, and the operator sees how much was granted before. A declined request stays declined for the month.
- **First request, granted at once**: a workspace's first request ever is granted when it is made, with half the
  month's seat allowance rounded up to whole hours (`Beta:FirstGrantPercent`, 50; 0 turns it off). It is recorded
  as granted by Kupro, the operator still gets the email, and it shows in the queue as decided. Every later request,
  in any month, waits for the operator.
- **Snapshot** stored with the request, so the operator and the pricing report don't have to reconstruct it:
  - seats, hours included and hours granted earlier this month;
  - hours used, split into meetings and voice;
  - when the hours reached 80 % and when they ran out (the warnings' times, `Warned80At` and `Warned100At`);
  - meetings held this month.

  These are counts and numbers only. Like the rest of the backoffice, no issue, transcript or meeting content
  ([task 040](completed/040-launch-access.md) "Operator").

### Deciding (operator)

- Web: a queue (prototype 03), oldest open request first. Beside the list, one request: its last three months, its
  hours per seat against the beta's median this month, the snapshot, the note and who asked. Buttons grant +25 %,
  +50 % or +100 % of the monthly allowance at once; "Other…" opens a dialog for any number of hours with a reply;
  "Decline…" asks for the reply. "Show decided" lists granted and declined ones too.
- `GET operator/hours-requests`: paged, filter by `open`, `granted` or `declined`; open ones oldest first, the rest
  newest first. Each row has the workspace, the people who asked, the note, the snapshot, the grants so far and the
  workspace's last three months of usage, plus the beta's median hours per seat this month.
- `POST operator/hours-requests/{id}/grant` `{ hours, note?, grantsSeen }`: adds `hours` to that workspace's budget for
  the request's month (whole hours, 1 to 100). Grants end with the month: the next month starts at the normal allowance.
  Only an open request takes a grant (409 `hours_request_not_open` otherwise), so a retried grant can't add the hours
  twice; a granted request gets more when its people ask again, which reopens it. `grantsSeen` is how many grants the
  operator saw: if there are more now (granted, then reopened, before a lost answer's retry), 409
  `hours_request_changed`. The CLI needs `--grants-seen`, the GRANTS column of `operator hours list`, so running
  the same command again after a reopen is refused too.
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
- CLI `kupro operator usage --months 6 [--csv]`. Web: a "Usage" view in `/operator` (prototype 03 Chart): the
  summary numbers, then hours per seat per workspace as bars against the 2 h line (Kupro's hours, ran out, own key),
  a month picker, the rows folded below, and a CSV download. MCP: the read-only `operator` tool gains `usage` and
  `hours-requests`.

### Budget

- `MeetingBudget.BudgetCentsAsync` adds the month's granted hours × `EuroPerHour` × 100. `MeetingUsageResponse`
  gains `hoursGranted`, and `hoursIncluded` stays the seat allowance. The UI then shows "12 h + 6 h from Kupro", and
  the 80 % and 100 % emails count against the total.
- A grant clears the month's 80 % and 100 % warnings, so the emails go out again against the new total.

### Surfaces ([ADR-001](../docs/adr/ADR-001-agent-parity.md))

| Operation | REST | CLI | MCP |
|---|---|---|---|
| Ask | `POST workspaces/{ws}/ai/hours-requests` `{ note? }` | `kupro ai request-hours [--note]` | `meeting action=request_hours` |
| See the state | `request` and `canRequest` on `usage` in `GET …/meeting-settings` | `kupro meeting settings` | `meeting action=usage` |
| List requests | `GET operator/hours-requests` | `kupro operator hours list` | `operator` (read) |
| Grant, decline | `POST operator/hours-requests/{id}/grant\|decline` | `kupro operator hours grant <id> --hours 6`, `… decline <id> --note` | opt-out: spends Kupro's money and emails people |
| Usage report | `GET operator/ai-usage` | `kupro operator usage` | `operator` (read) |

### Data

- `AiHoursRequest` (tenant-owned, [ADR-009](../docs/adr/ADR-009-multi-tenancy.md)): workspace, month, status, the
  people who asked (the person's human membership and time, also when their agent asked), note, snapshot, decisions (grants with hours, operator and time; a decline with
  its note). Unique on (workspace, month). One migration.
- Deleted with the workspace. The privacy policy's retention table gains a row (who asked, the note, usage numbers;
  kept while the workspace exists). The owner reviews the wording.

## Decisions (the owner, 2026-12-04)

- **OQ-1**: Which prototype. Picked from [`pick.html`](../prototypes/ai-hours/pick.html): tester 01 One click,
  operator 03 Queue, usage 03 Chart.
- **OQ-2**: Who may ask: any Owner or Member, because the person who hits the limit is often in a meeting.
- **OQ-3**: Show the button from 80 %: yes, so a team can ask before a meeting stops.
- **OQ-4**: Grant the first request automatically: yes, +50 % of the monthly allowance, once per workspace.

## Acceptance

- [x] The prototype pick and OQ-2 to OQ-4 are recorded here before any `web/` code.
- [x] Without `Beta:InviteOnly`, `canRequest` is false and asking returns 404 (self-hosted is unchanged).
- [x] Asking below 80 % returns 409 `hours_not_low`; asking after a decline this month returns 409
      `hours_request_declined`. A guest gets 403.
- [x] A workspace's first request is granted at once with +50 % (rounded up); its second, in any month, stays open.
- [x] A second ask in the same month adds the person to the open request. A parallel test shows one request.
- [x] A grant raises the budget at once: the microphone works again and the next 100 % warning counts the total.
      The grant ends on the 1st (time-provider test).
- [x] Decline needs a note. Grant and decline each leave an `OperatorAction`, and the people who asked, the Owners and
      members with billing access get the email once.
- [x] The operator email goes to `Beta:OperatorEmail` on open and reopen. Without the setting, there is only a log line.
- [x] Operator endpoints return 403 for non-operators and for every API token. No response contains workspace
      content (DTO shape test).
- [x] The usage report matches the ledger for a seeded set of workspaces and months.
- [x] Parity test passes; the grant and decline opt-outs are recorded.
- [x] Web: the button and its states in the meeting panel, the voice card and Settings → AI; the operator views, built
      to the pick. EN and DA. E2E: run out, ask, the operator grants, the microphone works
      (`ai-hours.beta.spec.ts`, on the beta stack).
- [ ] Deploy runbook: `BETA_OPERATOR_EMAIL`. Privacy policy row reviewed by the owner. The runbook row is done; the
      review is part of manual step E2.

## Progress

- **2026-12-04**: built to the pick.
  - API, CLI and MCP: `Features/Beta/HoursRequests.cs`, `Features/Operators/OperatorHours.cs`, one migration
    (`AiHoursRequests`: the request, its askers and its grants, plus `meeting_usage.seats` for the report). Asking
    takes an advisory lock per workspace, so parallel asks make one request. Integration tests in
    `HoursRequestTests` cover every API acceptance item above.
  - Web: `features/ai/HoursAsk.tsx` in the meeting panel, the voice card and Settings → AI;
    `features/operator/HoursViews.tsx` for the queue and the usage chart. Component tests for both.
  - Deploy: `BETA_OPERATOR_EMAIL` (AppHost parameter, compose, runbook; the go-live kit sets
    `contact@<domain>`). Privacy policy rows added for the owner's review (manual step E2).
  - **Gap**: the E2E flow `ai-hours` (run out, ask, grant, microphone works) isn't automated: the E2E stack runs
    without beta mode and without metered AI, so nothing can run out. Recorded in `tests/e2e/flows.ts` and
    [task 039](039-safe-delivery.md). The operator views are opened in `operator.spec.ts`.
- **2026-12-04, review**: only an open request can be granted (409 `hours_request_not_open`), so a declined one stays
  declined and a retried grant can't add the hours twice; an agent asks only while
  its person is an active Owner or Member; the request keeps when the month first reached 80 % and ran out, since a
  grant clears the meter's warnings; a note can follow the first request's automatic grant without reopening it; the
  grant email mentions the microphone only if it was off. The tables are left out of the workspace export, like the
  AI ledger. A grant names the grants it saw (`grantsSeen`), so a retry after the request was granted and
  reopened is refused (409 `hours_request_changed`). The voice card says the microphone is back only after a
  successful refresh.
- **2026-12-05**: the E2E flow `ai-hours` closes the gap. The beta stack (`tests/e2e/compose.beta.yaml`, its own
  runner in `e2e.yml`, ADR-023 IMP-009) runs with `Beta:InviteOnly` and a stand-in AI vendor (`fake-ai.ts`); one
  hour a seat at €1 and the stand-in's token counts let one typed sentence use up a new workspace's month.
  `ai-hours.beta.spec.ts`: the operator invites, the invitee creates a workspace, runs out in a meeting and asks from
  the meeting panel (granted at once, the first request), checks that the microphone works, runs out again, asks from
  the voice card, the operator grants +100 % in the queue, and the microphone works again.
- **2026-12-06, review**: the operator's grant or decline pushes a `meetings` change to the workspace
  (`RealtimeEvents.MeetingUsageChangedAsync`), so an open meeting panel refetches its usage and the microphone comes
  back without a reload. Covered in `HoursRequestTests` and the E2E flow.
