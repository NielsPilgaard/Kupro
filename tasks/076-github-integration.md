---
title: 'Task 076: GitHub integration: issue keys in branches, commits and pull requests'
description: >-
  A workspace connects GitHub through a Kupro GitHub App. A branch, commit or pull request that names an issue key is
  linked on the issue, and opening, merging or closing the pull request moves the issue's state. The first Git
  integration in product.md; GitLab follows in 077. Draft: D1 to D4 need the owner first.
status: 'Todo: decide D1 to D4 first'
phase: 1
depends_on: ['004', '008', '044']
purpose: 'Implementation spec for task 076.'
---

# Task 076: GitHub integration

## TL;DR

- **Why**: agents and developers work in Git. When a pull request for `KUP-12` opens, the issue should be "in review"
  without anyone touching Kupro, and the issue should show the code that changed. Planned in
  [product.md](../docs/product.md) Integrations, with no task until now.
- **What**: a Kupro GitHub App, installed per GitHub organisation or account and connected to one workspace. Its
  webhooks link branches, commits and pull requests that name a key, and move the issue: pull request opened →
  `inReview`, merged → `done`. The issue panel shows the links with their live state.
- **Where**: new `Features/Git/` (connection, links, provider-neutral rules, GitHub adapter), an inbound webhook
  endpoint, the issue response and `IssuePanel.tsx`, Settings → Integrations, `Kupro.Cli`, `KuproTools.cs`.
- **Not**: creating branches or pull requests from Kupro, syncing GitHub Issues (that is import, task 027), CI status,
  code search.

## Open questions (proposals, for the owner)

- **D1: Vendor policy.** GitHub is in [ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md) for source and CI with no
  customer data. Here Kupro receives the customer's branch names, commit messages and pull request titles from GitHub
  and stores them. **Proposal**: the customer's GitHub is their system, like an import source; Kupro stores only what it
  needs to show the link (title, URL, state, author login) and sends nothing back but the link comment in D3. One line
  in ADR-006.
- **D2: State transitions.** **Proposal**: opened (not draft) → `inReview`, merged → `done`, closed without merge →
  no change. Never move an issue backwards, and never move one that is already `done` or `canceled`. A workspace
  can turn transitions off and keep the links.
- **D3: Write back to GitHub?** **Proposal**: one comment on the pull request with the issue's title and link, edited
  in place when more keys are added. Off by default.
- **D4: Which keys?** **Proposal**: `KEY-123` anywhere in the branch name, pull request title or body, or a commit
  message, case-insensitive; old keys from an import resolve through key aliases
  ([ADR-019](../docs/adr/ADR-019-import.md)). `#123` alone is never matched, because it is GitHub's own number.

## Scope (with the proposals)

- `GitConnection` (`WorkspaceId`, provider, installation id, account name, enabled) and `GitLink` (`WorkspaceId`,
  issue, kind branch/commit/pull request, provider id, URL, title, state, author, updated). One link per issue and
  item; webhooks update it in place.
- The inbound endpoint checks GitHub's `X-Hub-Signature-256`, deduplicates on the delivery id, and does the work in
  the outbox, not in the request, so GitHub always gets a fast `200`.
- The key match, the transition rule (D2) and the "which links show" rule are pure functions shared with 077.
- A transition is an ordinary issue update by a "GitHub" actor, so it shows in history, realtime and webhooks (075).
- Settings → Integrations: connect (the GitHub App install flow), the connected accounts, transitions on or off,
  disconnect (keeps the links, stops updates).
- CLI: `kupro git status`, `kupro git links KUP-12`. MCP: the links are on `get_issue`; connecting stays in the web,
  because it is an OAuth click.
- The GitHub App itself, its private key and webhook secret are new production parameters
  ([deploy runbook](../docs/runbooks/deploy.md)), and registering the App is a manual step.

## Acceptance criteria

- [ ] D1 to D4 decided and recorded here.
- [ ] A pull request naming `KUP-12` shows on the issue; opening it moves the issue to `inReview`, merging to `done`.
- [ ] A bad signature is refused, and a delivery sent twice changes nothing the second time.
- [ ] An imported issue is found by its old key.
- [ ] Turning transitions off keeps the links and stops the state changes.

## Testing

- Unit: key matching (branch names, titles, aliases, `#123` ignored), the transition rule.
- Integration: recorded GitHub webhook payloads replayed against the endpoint (the `RecordedHttp` pattern from the
  imports), tenancy (an installation connected to another workspace never touches this one).
- Vitest: the links section in the issue panel, Settings → Integrations.
