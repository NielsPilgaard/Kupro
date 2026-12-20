---
title: 'ADR-013: Seats and Billing Model'
status: 'Proposed'
date: '2026-10-10'
authors: 'Niels'
tags: ['business', 'billing', 'tenancy']
supersedes: ''
superseded_by: ''
description: >-
  Hosted Kupro is billed per workspace by seat: every active human Owner or Member, paid in advance, €9 a month
  or €90 a year, plus a Custom plan for large organisations. Kupro flags seats nobody uses so owners can free them
  before renewal. 30-day trial, no free plan. The meeting agent is in every plan, limited by a monthly AI budget per
  workspace. Guests are free up to 5 per seat, agents 1 per seat; billing access is a per-member flag Owners grant.
  Hosted Kupro launches as a free private beta: a waitlist, invites in batches, free access for invited workspaces,
  and more AI hours on request. Trials open with paid plans. Billing code is in the main codebase (FSL, ADR-024).
---

# ADR-013: Seats and Billing Model

## TL;DR

- Billing unit = workspace. One subscription per workspace, billed by the payment vendor (Alunta in the
  register, [ADR-006](ADR-006-eu-vendor-policy.md); OQ-5 decides when paid plans open).
- Seat = member with kind `human`, role Owner or Member, status `active`. Counted from the Member table, with no
  separate seat entity. A seat costs whether or not the person uses it.
- Plans, paid in advance: **Monthly** €9 / 69 kr a seat, **Yearly** €90 / 690 kr a seat (two months free), and
  **Custom** for large organisations ("get in touch with your requirements"), set up by hand with the payment vendor.
- Idle seats (no activity in 30 days) are flagged, and owners are told before a yearly renewal so they can deactivate them.
- Members have a status (`invited` / `active` / `deactivated`) from task 003, so seat counting needs no migration later.
  Imports add `placeholder` (no login, no seat).
- No free plan: a 30-day trial of everything, then paid seats. The workspace is read-only (exportable) until it subscribes.
- Meeting agent: in the trial and the paid plan. Monthly AI budget per workspace (2 h per seat pooled, 2 h for the
  whole trial); when spent, the microphone stops and typed text uses keyword matching. A workspace's own AI key
  skips the budget, in every plan ([ADR-022](ADR-022-ai-providers-byok.md)). During the beta a workspace running
  low can ask for more: the first time it gets +50 % at once, after that the operator decides.
- Guests (view and comment) are free, up to 5 per seat. Agents are included, 1 per seat: a seat is a person and their
  agent. Billing access is a flag on any human member; Owners always have it.
- Launch as a free private beta: people join a waitlist on the site, the operator invites them in batches, and an
  invited person's workspace has free access. Trials, paid plans and the payment vendor (OQ-5) come later. Billing
  code lives in the main codebase (OQ-3).

## Status

**Proposed**

## Context

Kupro targets teams and will be sold as a seat-priced SaaS. Auth and membership are built per user from the start
([ADR-005](ADR-005-auth-keycloak.md), task 003), but nothing defines what a seat is. That definition shapes the
Member entity (task 003) and is awkward to retrofit once workspaces have data.

Being agent-first makes this harder. Agents are workspace members of kind `agent`
([ADR-008](ADR-008-work-item-model.md) OQ-3) but act on behalf of a user ([ADR-001](ADR-001-agent-parity.md)).
Pricing agents like humans would penalise the core use case. Leaving them unlimited invites one human seat
running a fleet of agents.

## Decision

- **Billing unit**: the workspace ([ADR-009](ADR-009-multi-tenancy.md)). A user in several workspaces takes a seat in each.
- **Seat**: `kind = human AND role IN (Owner, Member) AND status = active`.
- **Plans** (decided 2026-10-18), excluding VAT, paid in advance:
  - **Monthly**: €9 / 69 kr a seat a month.
  - **Yearly**: €90 / 690 kr a seat a year, two months free.
  - **Custom**: for large organisations with their own requirements (a yearly invoice, purchase orders, a negotiated
    price or terms). The pricing page says "get in touch"; the subscription is set up by hand with the payment vendor.
  - Adding a seat mid-period is charged pro rata from that day. Removing one takes effect at the next renewal, with
    no refund for the rest of the period.
- **Idle seats**: a seat with no activity for 30 days is flagged in member settings and in the members list over the
  API, CLI and MCP ([ADR-001](ADR-001-agent-parity.md)). Owners get an email 30 and 7 days before a yearly renewal
  listing the idle seats, so they can deactivate them first. Activity = any authenticated request by the member, or by
  an agent token acting for them.
- **Guests** (decided 2026-10-18): free, up to 5 per seat. A guest can read everything, comment and attach files,
  but not create or edit work, so a guest can't stand in for a paid member. The cap protects the server: every guest
  is a session, a realtime connection and requests that pay nothing. Active guests and pending guest invites count;
  an invite or role change past the cap is refused. Dropping below the cap later (a seat deactivated) keeps existing
  guests and only blocks new ones. Trials use the same ratio. Self-hosted has no cap.
- **Billing access** (decided 2026-10-18): a `CanManageBilling` flag on a human member, not a role, so it combines
  with any role and doesn't add a seat. Owners always have it. It allows seeing usage and cost and managing the
  subscription; card details stay in the payment vendor's hosted pages and never reach Kupro. A finance person with no project
  work joins as a guest with the flag. Agents never get it.
- **Member status**:
  - `invited`: no seat until the invite is accepted.
  - `active`: counts as a seat.
  - `deactivated`: no access and no seat, but history and attribution are kept. Members are deactivated, never deleted.
  - `placeholder`: a person from an imported tracker, with no login and no seat, outside the guest cap. It holds
    their history until they are invited or merged into a member ([ADR-019](ADR-019-import.md)).
- **Trial, no free plan** (decided 2026-10-15): a new workspace gets 30 days of the full product, meeting agent
  included, with no card, for any number of people. Then it subscribes for the seats it has at that point.
  Unpaid, it turns read-only (export still works, task 016) and is deleted 30 days later, with emails before each step.
  Trials open with paid plans, not before (see "Private beta").
- **Agents** (decided 2026-11-29, OQ-2): included, 1 per seat, pooled across the workspace like guests. A seat is a
  person and the agent they pilot. Active agent members count; creating an agent past the cap is refused, and
  agents that already exist keep working when the cap drops. Trials and free access use the same ratio. Self-hosted
  has no cap.
- **Private beta** (decided 2026-11-30, replaces "launch with trials" from 2026-11-29): hosted Kupro opens with no
  checkout and no self-serve trial. People join a **waitlist** on the site (email, three optional questions, double
  opt-in) and the operator **invites** them in batches. An invite lets its holder create a workspace; anyone can
  still sign up to join a workspace they were invited to as a member. Every beta workspace has **free access**,
  open-ended: it is treated as paid for every rule here (seat-based AI allowance, guest and agent caps); only the
  charge is missing. When paid plans open, the trial above starts for new workspaces, and beta workspaces stay free
  until the operator ends it, with notice.
  - Why: a free beta is an easier ask than a trial that ends in a payment decision; batches keep AI spend and
    support load in step with what we can carry before revenue; the operator picks who comes in first (teams leaving
    Jira or Azure DevOps, teams running coding agents); the list is the audience for the paid launch. It also moves
    the trial's expiry, read-only and deletion machinery to when there is something to subscribe to.
  - The waitlist is stored in Kupro's own database, not a newsletter service, so it adds no vendor
    ([ADR-006](ADR-006-eu-vendor-policy.md)). Entries never confirmed are deleted after 7 days, entries never invited
    after 12 months, and every email has a link that removes the entry.
- **Operator** (decided 2026-11-29): Kupro's own staff, a Keycloak realm role, separate from workspace roles. Over
  the API and CLI, and a web backoffice, the operator lists workspaces with their owners, seat, guest and agent
  counts, access state and AI usage, works the waitlist and sends invites; once trials open, the operator also
  extends trials and grants or ends free access. The operator sees no workspace content (issues, comments, files,
  meetings), and every operator action is logged. Two exceptions, each sent by the person who saw it. A voice command
  that a person chose to send to Kupro ([task 059](../../tasks/completed/059-voice-reports.md)), which an operator can open and
  play, without seeing who sent it or from which workspace. Each opening and each listen is logged, and the MCP
  `operator` tool gives only the counts. And a report from Kupro's own feedback button
  ([task 047](../../tasks/047-feedback-widget.md) §5, 2026-12-20): an issue in the operator's own workspace, with the
  sender's name and a screenshot in which what people wrote is blurred. The unblurred screenshot is for that
  workspace's Owners only, and the dialog says so before it is sent.
- **Self-hosted**: no seat limit. Entitlement checks resolve to "unlimited" when no access or billing configuration is present.
- **Non-profits and education** (decided 2026-10-18): the paid plan free on request, without the meeting agent (an AI
  allowance of 0 hours). Seats cost us next to nothing, but every meeting hour is about €0.69 in vendor fees
  ([ADR-015](ADR-015-meeting-agent-vendors.md)) and a free workspace pays none of it back. Typed transcripts still get
  keyword proposals, which use no LLM, and a workspace with its own AI key gets the meeting agent at no cost to us
  ([ADR-022](ADR-022-ai-providers-byok.md)).

### Meeting agent usage (decided 2026-10-15)

Speech-to-text and LLM calls cost money per use ([ADR-015](ADR-015-meeting-agent-vendors.md)); seats don't. One
workspace leaving the agent on all day must not cost more than it pays.

- **In the trial and the paid plan.** The meeting agent is a core feature, so the trial includes it.
- **One budget, two meters.** Each workspace has a monthly AI budget, kept in euro-cents at configured rates. Speech
  seconds (per microphone stream) and LLM input and output tokens (from the API's `usage`) both draw from it, so the
  margin holds whatever the mix of speech and typed text, and whichever model is configured.
- **Allowance**, shown to people as meeting hours: 2 hours per seat a month, pooled across the workspace; 2 hours
  in total for a trial, whatever its size, so inviting extra people doesn't buy hours. Both are configuration.
  Owners are warned at 80 %. Cut from 5 hours on 2026-10-17, when the extraction model changed and an hour went from about €0.32
  to €0.69 ([ADR-015](ADR-015-meeting-agent-vendors.md) IMP-006); 2 hours is at most about €1.40 per seat, and a
  6-person team's daily 15-minute standups (≈ 5.5 h) fit in its 12. The trial was cut from 10 hours the same day to
  keep spend low before revenue: at most about €1.40 per trial, enough for 8 standups of 15 minutes.
- **When it runs out**: the microphone stops. Text sent through the API, CLI or MCP still produces proposals with the
  offline keyword extractor, which uses no LLM. The feature gets less clever; it never disappears. Resets each month.
- **Guards on every call and meeting**: a `max_tokens` limit on LLM output, a pause after 10 minutes without speech, a
  3-hour meeting limit, and a server-wide daily spending ceiling that turns the agent off for everyone.
- **A workspace's own AI key** (decided 2026-11-26, changes the earlier "not now"): a workspace may connect its own
  Scaleway key or EU endpoint in any plan, the trial and non-profits included. Calls on it skip the budget and the
  daily ceiling, and a failing key never falls back to Kupro's ([ADR-022](ADR-022-ai-providers-byok.md)).
- **More hours on request, during the beta** (decided 2026-12-04): a beta workspace that has used 80 % of its hours
  can ask Kupro for more, from the app, API, CLI or MCP; any Owner or Member may ask. A workspace's first request is
  granted at once with half its monthly allowance. The operator reads every later one with the month's usage and
  grants extra hours for the rest of that month or declines with a reply. Grants are free and end with the month. Why: a team stuck mid-month is a team we'd rather hear from, and how often and how early teams
  run out is the evidence for the seat price and OQ-4. Built in [task 043](../../tasks/completed/043-ai-hours-request.md),
  with a usage report across workspaces for pricing. When paid plans open, this is replaced by extra-hour packs or a
  higher tier, whichever the data supports.
- **Not now**: extra-hour packs (only if customers ask), a higher seat tier with more hours (later, OQ-4).
  Self-hosters configure their own endpoints and keys and have no budget unless they set `MeetingAgent:Budget`.

## Open questions

- **OQ-1**: Resolved 2026-10-18: guests are free, up to 5 per seat (see Decision).
- **OQ-2**: Resolved 2026-11-29: agents are included, 1 per seat (see Decision). Revisit with usage data.
- **OQ-3**: Resolved 2026-11-30: billing code, the payment integration included, lives in the main codebase, which
  is under the FSL ([ADR-024](ADR-024-licensing-fsl.md)); there is no `ee/` folder. An `IEntitlements` seam resolves
  to "unlimited" when no access or billing configuration is present, so self-hosters get no seat, guest or agent
  limits. The AI budget is separate: it applies only when the server sets `MeetingAgent:Budget` (task 017).
- **OQ-4**: A higher seat tier with a larger meeting allowance. Not at launch; revisit with usage data (the beta's
  hours requests and usage report, task 043).
- **OQ-5**: Payment vendor, decided when paid plans open. Leaning (2026-11-29): a Danish acquirer, QuickPay or
  OnPay, with or without Alunta on top for subscriptions, so the sub-processor list stays EU
  ([ADR-006](ADR-006-eu-vendor-policy.md)). Stripe was considered for its fee-per-payment pricing before revenue, but
  is US-owned. Compare fixed fees when the time comes; until then nothing is charged, so nothing is paid.

## Consequences

### Positive

- **POS-001**: Seat count is a single indexed query over Member, with no sync between two sources of truth.
- **POS-002**: Deactivation keeps activity history intact while freeing the seat.
- **POS-003**: The AI budget caps the cost of a workspace at a known share of its price, whatever model ADR-015 picks.
- **POS-004**: With Alunta (OQ-5), both plans are license plans: seat changes, proration and renewals need no billing logic of ours.
- **POS-005**: Yearly brings cash up front, and the next invoice can be read off the member list.

### Negative

- **NEG-001**: Status adds a check to every authorization path (deactivated members must be rejected).
- **NEG-002**: A team that runs more agents than people must add seats or deactivate agents.
- **NEG-003**: Allowances in hours are approximate: an hour of dense speech with a large workspace costs more than a quiet one.
- **NEG-004**: Every invite is a purchase decision, so some organisations will onboard fewer people. Idle-seat
  alerts help owners clean up before renewal.

## Alternatives Considered

### Per-user billing across workspaces

- **ALT-001**: **Description**: One subscription per user, covering every workspace they belong to.
- **ALT-002**: **Rejection Reason**: Teams buy tools, not individuals; it doesn't match how startups pay.

### Flat price per workspace

- **ALT-003**: **Description**: One price regardless of team size.
- **ALT-004**: **Rejection Reason**: Under-charges larger teams and makes seat-based enterprise upsell harder.

### Pay only for people active that month (fair billing)

- **ALT-005**: **Description**: A seat is a member who used Kupro in the calendar month, so idle people cost €0.
  Monthly billed in arrears; yearly either prepaid with idle seat-months returned as credit, or a 12-month agreement
  still billed monthly (tried 2026-10-17 to 18).
- **ALT-006**: **Rejection Reason** (2026-10-18): it doesn't combine with a yearly plan paid up front. Credit needs a
  ledger Alunta doesn't have, and a yearly plan billed monthly isn't a yearly plan. Idle-seat alerts let owners spot
  unused seats themselves, with none of the billing code.

### Founding-team discount

- **ALT-007**: **Description**: 50 % off for the first 25 paying workspaces for as long as they stay, in return for a
  quarterly feedback call; stacked with yearly, €45 a seat a year.
- **ALT-008**: **Rejection Reason** (2026-10-18): the meeting agent's allowance would cost up to 37 % of a founding
  yearly seat ([ADR-015](ADR-015-meeting-agent-vendors.md) IMP-006 cost), more than we can carry before revenue.

## Implementation Notes

- **IMP-001**: Task 003 adds `Member.Status` and deactivate (not delete) semantics.
- **IMP-002**: Deactivating a member revokes their API tokens ([ADR-005](ADR-005-auth-keycloak.md)), and their agent tokens with them.
- **IMP-003**: Member count index: `(workspace_id, kind, status)`.
- **IMP-004**: [Task 040](../../tasks/completed/040-launch-access.md) builds the private beta (waitlist, invites, the
  workspace-creation gate), the agent cap and the operator backoffice. [Task 041](../../tasks/041-trial-lifecycle.md)
  builds the trial lifecycle and the free-access end when paid plans open. The billing task (checkout, webhooks,
  quantity sync) is written once OQ-5 is decided; it is not part of v1.
- **IMP-005**: The AI budget, meters and guards are [task 017](../../tasks/completed/017-meeting-agent-budget.md). Until task 041
  adds the trial state, every workspace gets the paid allowance for its active human Owners and Members, and a Scaleway billing alert
  is the outer brake.
- **IMP-006**: `Member.LastActiveAt`, set where a request's member is resolved (an agent token sets it for the human
  it acts for). At most one write per member per day, behind an in-memory guard ([ADR-010](ADR-010-performance-budget.md)).
  Drives the idle-seat flag and the renewal emails.
- **IMP-007**: Alunta mapping ([API reference](https://app.alunta.com/docs/v1)), checked 2026-10-18. It applies if
  OQ-5 keeps Alunta; another vendor needs the same four parts:
  - Two `license_based` plans, Monthly (€9) and Yearly (€90), with `license_decrease_behavior: next_renewal`: an added
    seat is prorated from the day it is added, a removed one is billed until renewal.
  - Kupro sets the subscription's quantity to the seat count whenever it changes
    (`PUT /subscriptions/{uuid}/quantity`), retried through an outbox if Alunta is down.
  - The trial stays in Kupro; the subscription is created through Alunta's checkout when the customer subscribes.
  - Custom subscriptions are created by hand in Alunta (any interval, invoice payment). Kupro links the workspace
    to the subscription and syncs the quantity the same way, unless the agreement fixes the seat count.
  - Webhooks (`invoice.*`, payment and subscription events) drive the read-only state for unpaid workspaces.
- **IMP-008**: The billing-access flag, a `[BillingAccess]` guard, the guest cap (`Members:GuestsPerSeat`, 5 on
  hosted, unset on self-hosted) and the members page are [task 018](../../tasks/completed/018-members-billing-access.md).
  Task 017's usage view and budget emails use that guard.
- **IMP-009**: [Task 040](../../tasks/completed/040-launch-access.md) built the private beta. `IEntitlements` (`Features/Beta/`)
  reads `Beta:InviteOnly` and `Members:AgentsPerSeat`; unset, workspaces are open and agents uncapped. Creating a
  workspace uses a bound invite in the same transaction. The meeting agent's own member (`meeting-agent`) is Kupro's,
  not one a person pilots, so it is outside the agent cap. The operator guard accepts only a Keycloak session from one
  of our clients with the `kupro-operator` realm role: every API token is refused, personal ones too, so a leaked token
  can't read across workspaces; `kupro operator` needs `kupro login`, and the MCP `operator` tool is read-only and listed
  only to operators. Confirmed waitlist entries go 12 months after confirming unless an invite to them is live or
  was accepted. Invite and confirmation links are random tokens stored as hashes; the removal link carries the address
  encrypted with Data Protection, so it works from every email without a stored token.

## Related Decisions

- [ADR-005](ADR-005-auth-keycloak.md) — identity and tokens; roles live in Kupro
- [ADR-006](ADR-006-eu-vendor-policy.md) — Alunta as billing vendor
- [ADR-024](ADR-024-licensing-fsl.md) — licensing; billing code is in the main codebase (OQ-3)
- [ADR-008](ADR-008-work-item-model.md) — agents as members
- [ADR-009](ADR-009-multi-tenancy.md) — workspace as tenant and billing unit
- [ADR-015](ADR-015-meeting-agent-vendors.md) — the speech and LLM vendors the AI budget pays for
- [ADR-022](ADR-022-ai-providers-byok.md) — a workspace's own AI key, which skips the budget
- [ADR-019](ADR-019-import.md) — placeholder members from imports
- [ADR-021](ADR-021-time-registration.md) — time registration is included in the seat
