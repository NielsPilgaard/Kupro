---
title: 'Task 040: Private beta, waitlist and the operator backoffice'
description: >-
  Hosted Kupro launches as a free private beta. Build the waitlist on the site, invites the operator sends in
  batches, the gate that lets only invited people create a workspace, the 1-agent-per-seat cap, and an operator
  backoffice over API, CLI and web to see workspaces and work the waitlist. Implements the private beta, agent and
  operator decisions in ADR-013, and sets up the separately licensed `ee/` folder (ADR-007) that holds most of it.
status: 'Todo'
phase: 1
depends_on: ['003', '017', '018']
purpose: 'Implementation spec for task 040.'
---

# Task 040: Private beta, waitlist and the operator backoffice

## TL;DR

- **Why**: hosted Kupro opens as a free private beta, with no checkout and no self-serve trial
  ([ADR-013](../docs/adr/ADR-013-seats-billing.md) "Private beta"). We need a waitlist, a way to let people in by
  batch, and to see who is using Kupro.
- **What**: a waitlist form on the site with double opt-in, invites, a gate on creating workspaces, the agent cap,
  and an operator role with a backoffice (API, CLI, then web after a prototype pick).
- **Where**: the first code in `ee/` ([ADR-007](../docs/adr/ADR-007-licensing.md)). The core gets seams with
  "unlimited" defaults; `ee/` holds the waitlist, invites, the gate, the cap value and the operator.
- **Not**: trial expiry, read-only, deletion and ending free access: [task 041](041-trial-lifecycle.md), when paid
  plans open. Checkout, invoices and payment: the billing task (ADR-013 OQ-5).

## Scope

### Core and `ee/`

- **`ee/` setup**: [`ee/LICENSE`](../ee/LICENSE) and the README and CONTRIBUTING notes are in (2026-11-30, a draft
  the owner reviews). `ee/src/Kupro.Ee/` references `Kupro.Api`, never
  the reverse; pick how hosted Kupro loads it (ADR-007 IMP-005) and say why in the PR. Its tests go in
  `ee/tests/Kupro.Ee.Tests/`; CI builds and tests with and without `ee/`.
- **In the core**: an `IEntitlements` seam whose default allows creating workspaces and sets no agent cap, so
  self-hosted stays unlimited. The core asks it in `WorkspaceService.CreateAsync` and in the agent count check, and
  shows "agents: n of m" from it. The AI allowance is unchanged: every beta workspace has free access, which gets
  the seat allowance (task 017's current rule).
- **In `ee/`**: everything below that stores or decides access: its own tables through its own `DbContext` and
  migrations (no `ee` columns on core entities), the `IEntitlements` implementation, the waitlist and invite
  services and emails, and the operator's service, controller, MCP tools and web screens.

### Waitlist

- `POST /api/v1/waitlist`, anonymous: `email` (required), `language` (`en`/`da`, from the page), and three optional
  answers: team size (`1`, `2-5`, `6-20`, `21+`), current tool (Jira, Azure DevOps, Linear, GitHub Issues, Trello,
  other, none), uses AI coding agents (yes, sometimes, no), plus a short free-text "what would make you switch"
  (max 500 characters). A consent checkbox is required; its text and the time are stored with the entry.
- Always answers 202 with the same body, whether the email is new, already listed or already invited, so the
  endpoint doesn't reveal who is on the list. A repeat sign-up updates the answers and re-sends the confirmation
  if the entry isn't confirmed.
- **Double opt-in**: a confirmation email (EN/DA, [ADR-011](../docs/adr/ADR-011-i18n.md)) with a single-use link;
  the entry counts only once confirmed. Unconfirmed entries are deleted after 7 days.
- **Abuse**: rate limit per IP and per email, a honeypot field, input length limits. No CAPTCHA (it would be a new
  vendor, [ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md)). CORS allows only the site's origin.
- **Retention and removal**: every waitlist and invite email has a link that deletes the entry at once. Entries
  never invited are deleted 12 months after confirming. Once an invite is accepted, the free-text and answers are
  kept with the account's invite record and the entry itself is removed.
- **Signed-in, no invite**: a signed-in user who may not create a workspace sees, on the SPA's create-workspace
  screen, that Kupro is in private beta, with a one-click "Join the waitlist" that uses their account email and
  skips the confirmation (the email is theirs). A small change to an existing screen (AGENTS.md rule 11 exempt).

### Invites and the gate

- The operator invites confirmed entries, one or a batch, or any email directly (someone met in person) with a note.
  An invite email (EN/DA) carries a single-use link to the app, valid 30 days; the operator can re-send, which
  issues a new link and voids the old.
- Opening the link signed in (or after signing up through Keycloak, which stays open so member invites from task 003
  keep working) binds the invite to that user, whatever email they signed up with.
- **Gate**: in hosted Kupro, `IEntitlements` lets a user create a workspace only with a bound invite that has not
  been used; creating one uses it, so one invite is one workspace. Otherwise `POST workspaces` returns 403
  `beta_invite_required`, over REST, CLI and MCP. Joining a workspace as an invited member is never gated.
- Every workspace created through an invite has free access, open-ended (ADR-013); the invite record (who, when,
  which entry, which workspace) is what task 041 turns into a free-access row.
- Workspaces that exist before the gate is switched on are left as they are; the operator sees them in the list.

### Agent cap

- `Members:AgentsPerSeat` (1 on hosted), read by the `ee` `IEntitlements`; the core default is no cap.
- `EnsureAgentMemberAsync` refuses a *new* agent member once active agents ≥ seats × cap; the token request returns
  409 `agent_cap_reached` with the cap in the body. Existing agents keep working. Reactivating an agent counts too.
- Members page and `kupro member list` show "agents: n of m".

### Operator

- Keycloak realm role `kupro-operator`, given by hand in the admin console (a manual step; add it to the realm file
  for local dev with one seeded operator user). Not a workspace role; an operator has no access to workspace routes
  unless they are also a member.
- `[Operator]` attribute guards `/api/v1/operator/*`. Agent tokens never pass it, even an operator's.
- Endpoints:
  - `GET operator/workspaces`: paged, search by name or owner email. Per row: name, slug, created, owners, seats,
    guests, agents, beta since (the invite), AI spend this month, last activity.
  - `GET operator/workspaces/{slug}`: the same plus the operator actions on it.
  - `GET operator/waitlist`: paged, filter by confirmed, invited, the three answers and language; search by email.
    Per row: email, language, answers, free text, joined, confirmed, invited, accepted.
  - `POST operator/invites` `{ entryIds?, email?, note? }`: invite entries or one email; `POST
    operator/invites/{id}/resend`; `DELETE operator/invites/{id}` voids an unused invite.
- Reads cross tenants: query with `IgnoreQueryFilters([TenantFilter])` in one `OperatorService`, with the comment
  ADR-009 asks for. Counts and metadata only: no issue, comment, file or meeting content is ever returned.
- Every operator write goes to an `OperatorAction` row (who, what, when, workspace or entry, note).
- **CLI**: `kupro operator workspace list|show`, `kupro operator waitlist list`, `kupro operator invite
  send|resend|void`. **MCP**: read tools only (workspaces, waitlist); invites are an explicit opt-out
  ([ADR-001](../docs/adr/ADR-001-agent-parity.md)): they email real people.
- **Web**: `/operator` in the SPA, shown only to operators, with a workspaces view and a waitlist view where entries
  can be selected and invited in a batch. Its screens live in `ee/web/` and the SPA builds without them. The CLI
  commands are thin HTTP clients and stay in the core CLI. Prototype first (AGENTS.md rule 11):
  [`prototypes/operator/`](../prototypes/operator/index.html) (made 2026-11-30: 01 Tables, 02 Triage queue, 03 Batch
  builder); the owner's pick is recorded here before any `web/` code. **Pick**: _not yet_.

### Site

- Every "Start a free trial" (header, hero, pricing, switch pages) becomes "Join the private beta" / "Bliv en del af
  den lukkede beta" (check the wording against the glossary in [branding.md](../docs/branding.md)), linking to a new
  beta page (`/beta`, `/da/beta`) with the form, a line on why there is a wait ("a small Danish team, EU-hosted,
  letting teams in by batch"), and a confirmation state. Prototypes:
  [`prototypes/beta/`](../prototypes/beta/index.html) (made 2026-11-30: 01 Email first, 02 Form and the why); the
  owner's pick is recorded here. **Pick**: _not yet_.
- Pricing: one tier, "Free during the private beta", every feature and the meeting agent; below it, the paid plans
  as "after the beta" with the prices hidden or shown (the `pricesPublic` switch, the owner's call); a FAQ line that
  beta workspaces stay free until we give notice. The trial copy stays in the i18n files for task 041.
- Terms get a beta clause in place of the trial clause; the privacy policy gains the waitlist (what is stored, why,
  the retention above, how to remove it). The CSP in `site/headers.conf` allows the form's request to the API.

## Acceptance

- [ ] With `ee/` deleted, the solution and SPA build and the core tests pass (a CI job); anyone can create a workspace.
- [ ] Waitlist: the same 202 for new, existing and invited emails; confirmation link works once; unconfirmed entries
      deleted after 7 days and uninvited ones after 12 months (time-provider tests); the removal link deletes at once.
- [ ] Rate limit and honeypot reject abuse; CORS refuses other origins.
- [ ] Gate: creating a workspace without an invite returns 403 `beta_invite_required` over API, CLI and MCP; with a
      bound invite it works once; an invited member joins a workspace without one (integration tests).
- [ ] An invite link binds to a user who signed up with another email; a re-sent invite voids the old link.
- [ ] Agent cap: the second agent in a one-seat workspace gets 409; existing agents keep working after a seat leaves.
- [ ] Operator endpoints: 403 for non-operators and for agent tokens (tests).
- [ ] No operator response contains workspace content (test asserts the DTO shape).
- [ ] Every operator write leaves an `OperatorAction` row.
- [ ] CLI commands and MCP read tools in the parity test; invite opt-outs recorded.
- [ ] Prototype picks recorded; `/operator` and the beta page built to them; E2E: join the waitlist, confirm, the
      operator invites, the invitee creates a workspace.
- [ ] The owner has reviewed `ee/LICENSE`, and the terms and privacy changes.
- [ ] Deploy runbook: the operator role step and any new parameter (`Members:AgentsPerSeat`, `Beta:*`, the site
      origin for CORS).
