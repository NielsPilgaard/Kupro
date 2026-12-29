---
title: 'Task 076: GitHub integration: issue keys in branches, commits and pull requests'
description: >-
  A workspace connects GitHub through a Kupro GitHub App. A branch, commit or pull request that names an issue key is
  linked on the issue, and a pull request that says it fixes the issue moves its state. The first Git integration in
  product.md; GitLab follows in 077.
status: 'Todo'
phase: 1
depends_on: ['004', '008', '044']
purpose: 'Implementation spec for task 076.'
---

# Task 076: GitHub integration

## TL;DR

- **Why**: agents and developers work in Git. When a pull request that fixes `KUP-12` opens, the issue should be "in
  review" without anyone touching Kupro, and the issue should show the code that changed. Planned in
  [product.md](../docs/product.md) Integrations, with no task until now.
- **What**: a Kupro GitHub App, installed per GitHub organisation or account and connected to one workspace. Its
  webhooks link branches, commits and pull requests that name a key. With `Fixes KUP-12`, an open pull request moves the
  issue to `inReview` and the merge to `done`. The issue panel shows the links with their live state.
- **Where**: new `Features/Git/` (connection, links, provider-neutral rules, GitHub adapter), an inbound webhook
  endpoint, the issue response and `IssuePanel.tsx`, Settings → Integrations, `Kupro.Cli`, `KuproTools.cs`.
- **Not**: creating branches or pull requests from Kupro, syncing GitHub Issues (that is import, task 027), CI status,
  code search.

## Decisions (owner, 2026-12-29)

- **D1: What Kupro stores.** Title, URL, state, author login, commit hash, and the paths a push to the default branch
  touched, so a code reference in a spec can show "changed since" ([091](091-reviewable-specs.md) part 4). Never source
  code. The customer's GitHub is their system, like an import source, and Kupro sends nothing to it. One line in
  [ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md).
- **D2: Only a closing keyword moves an issue.** GitHub's own words, `close`, `closes`, `closed`, `fix`, `fixes`,
  `fixed`,
  `resolve`, `resolves` or `resolved`, right before the key and in any case. Work that only makes progress on an issue
  must not close it.
  - A pull request into the default branch that says `Fixes KUP-12` in its description or a commit message moves the
    issue to `inReview` when it is open (not draft), and to `done` when it merges. A commit pushed straight to the
    default branch with a keyword moves it to `done`.
  - Each key needs its own keyword, as on GitHub: `Fixes KUP-12, KUP-13` closes only KUP-12.
  - Nothing moves on a mention, on a merge into another branch, or on closing without merging. An issue never moves
    backwards, and one that is `done` or `canceled` stays there. A workspace can turn transitions off and keep the
    links.
- **D3: No comment on the pull request. The key itself becomes a link**, through GitHub's own autolinks: the prefix
  `KUP-` and the issue's address, `/w/<workspace>/p/KUP?issue=KUP-<num>`.
  - A repository admin adds one per Kupro project. Settings → Integrations shows the two values to copy and a ready
    `gh api` command per repository.
  - Kupro doesn't add them itself: GitHub wants write access to repository administration for that, far more than this
    feature should ask for.
  - GitHub lists autolinks for Pro, Team and Enterprise plans. Without them the key stays plain text on GitHub, and
    everything in Kupro works the same. Check what a public repository on the Free plan gets when building.
- **D4: Any mention links, only a keyword closes.** `KEY-123` anywhere in the branch name, pull request title or
  description, or a commit message links it, in any case. Old keys from an import resolve through key aliases
  ([ADR-019](../docs/adr/ADR-019-import.md)). `KUP-12 D1` links the decision as well as the issue (091), so `GitLink`
  can point at a decision. `#123` alone is never matched, because it is GitHub's own number.

## Scope

- `GitConnection` (`WorkspaceId`, provider, installation id, account name, enabled) and `GitLink` (`WorkspaceId`, issue,
  kind branch/commit/pull request, decision, provider id, URL, title, state, author, updated). One link per issue and
  item; webhooks update it in place.
- The inbound endpoint checks GitHub's `X-Hub-Signature-256`, deduplicates on the delivery id, and does the work in
  the outbox, not in the request, so GitHub always gets a fast `200`.
- The paths touched on the default branch are stored per push. GitHub sends at most 2,048 commits in one push event;
  beyond that, read the rest from its API.
- The App asks for read access only: contents (for push events), pull requests and metadata.
- The key match, the transition rule (D2) and the "which links show" rule are pure functions shared with 077.
- A transition is an ordinary issue update by a "GitHub" actor, so it shows in history, realtime and webhooks (075).
- Settings → Integrations: connect (the GitHub App install flow), the connected accounts, transitions on or off,
  disconnect (keeps the links, stops updates).
- CLI: `kupro git status`, `kupro git links KUP-12`. MCP: the links are on `get_issue`; connecting stays in the web,
  because it is an OAuth click.
- The GitHub App itself, its private key and webhook secret are new production parameters
  ([deploy runbook](../docs/runbooks/deploy.md)), and registering the App is a manual step.

## Acceptance criteria

- [x] D1 to D4 decided and recorded here.
- [ ] A pull request saying `Fixes KUP-12` shows on the issue; opening it moves the issue to `inReview`, merging to
  `done`.
- [ ] A pull request that only mentions `KUP-12` shows on the issue and never moves it, merged or not.
- [ ] With the autolink from Settings added, `KUP-12` in a pull request on GitHub opens the issue in Kupro.
- [ ] A bad signature is refused, and a delivery sent twice changes nothing the second time.
- [ ] An imported issue is found by its old key.
- [ ] Turning transitions off keeps the links and stops the state changes.

## Testing

- Unit: key matching (branch names, titles, aliases, `#123` ignored), closing keywords (all nine, any case, several
  keys, a merge into another branch), the transition rule.
- Integration: recorded GitHub webhook payloads replayed against the endpoint (the `RecordedHttp` pattern from the
  imports), tenancy (an installation connected to another workspace never touches this one).
- Vitest: the links section in the issue panel, Settings → Integrations.
