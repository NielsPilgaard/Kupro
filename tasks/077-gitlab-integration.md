---
title: 'Task 077: GitLab integration (gitlab.com and self-managed)'
description: >-
  The GitHub integration from 076 for GitLab: issue keys in branches, commits and merge requests are linked and move
  the issue's state, on gitlab.com and on a customer's own GitLab server. Reuses 076's rules; only the adapter is new.
status: 'Todo: after 076'
phase: 1
depends_on: ['076']
purpose: 'Implementation spec for task 077.'
---

# Task 077: GitLab integration

## TL;DR

- **Why**: Danish and EU public-sector and enterprise teams often run their own GitLab, and they are the customers
  who care most about sovereignty. Next after GitHub in [product.md](../docs/product.md) Integrations.
- **What**: a GitLab adapter for 076's `Features/Git/`: connect a group on gitlab.com or a self-managed server, receive
  its webhooks, and link and move issues with the same rules. Merge requests take the place of pull requests.
- **Where**: `Features/Git/` (a GitLab adapter next to the GitHub one), Settings → Integrations.
- **Not**: anything 076 leaves out; GitLab's own issues and epics (an import connector, not this task).

## Open questions (proposals, for the owner)

- **D1: How to connect.** GitLab has no app install like GitHub's. **Proposal**: a group access token with `api`
  scope, pasted in Settings, and Kupro registers the group webhook itself with a secret it makes. The token is stored
  encrypted like AI connection keys ([ADR-022](../docs/adr/ADR-022-ai-providers-byok.md)). Group webhooks need GitLab
  Premium or Ultimate; on a Free group Kupro registers one project webhook per project the token can see instead, and
  adds it to projects created later when it next syncs. Research before building: which token types a Free group on
  gitlab.com can create.
- **D2: Self-managed servers.** **Proposal**: the base URL is a field; the SSRF guard from 075 applies, so a server on
  a private network can't be reached from hosted Kupro. Self-hosted Kupro (after v1) lifts that.

## Scope

- The GitLab adapter maps merge request, push and branch events onto 076's link and transition rules. Draft merge
  requests count as draft pull requests.
- The webhook is checked with GitLab's `X-Gitlab-Token` and deduplicated on `X-Gitlab-Event-UUID`.
- Disconnecting removes the webhook from the group when the token still allows it.

## Acceptance criteria

- [ ] D1 and D2 decided and recorded here, the GitLab tier rule included.
- [ ] A merge request on gitlab.com naming `KUP-12` shows on the issue and moves it like a GitHub pull request.
- [ ] A self-managed server on a public address works with the same flow.
- [ ] A wrong token is refused.

## Testing

- Integration: recorded GitLab webhook payloads replayed, connect and disconnect against a recorded GitLab API.
- A live run against a gitlab.com sandbox group (manual step).
