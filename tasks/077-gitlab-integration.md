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

## Decisions (owner, 2026-12-29)

- **D1: A token where the plan allows it, a webhook by hand where it doesn't.**
  - **gitlab.com Premium or Ultimate, and self-managed**: a group access token with `api` scope, pasted in Settings.
    Kupro registers the webhook with a secret it makes, and stores the token encrypted like AI connection keys
    ([ADR-022](../docs/adr/ADR-022-ai-providers-byok.md)). Group webhooks need Premium or Ultimate, so on a self-managed
    Free server Kupro registers one per project the token can see, and adds later projects when it next syncs.
  - **gitlab.com Free**: group and project access tokens aren't available there, and a personal token would give Kupro
    everything that person can reach. So Settings shows a webhook URL and secret to paste into each project, and Kupro
    stores no token.
- **D2: Self-managed servers on a public address only.** The base URL is a field, and 075's SSRF guard applies: this
  task builds the guard if 075 hasn't. Self-hosted Kupro (after v1) lifts the limit.

## Scope

- The GitLab adapter maps merge request, push and branch events onto 076's link and transition rules. Draft merge
  requests count as draft pull requests.
- 076 D2's keywords work the same. GitLab's own default list has more forms; check it when building and accept those
  too.
- **Keys as links on GitLab** (076 D3): GitLab's custom issue tracker setting, on every plan. It ignores the prefix and
  passes on only the number, so it is right only when the GitLab project belongs to one Kupro project. Settings says so
  where it shows the values to copy.
- GitLab puts only the newest 20 commits in a push event, and sends none for a push that changes more than three
  branches. With a token, Kupro reads the missing commits from the API; without one, "changed since" can miss some, and
  Settings says so.
- The webhook is checked with GitLab's `X-Gitlab-Token` and deduplicated on `X-Gitlab-Event-UUID`.
- Disconnecting removes the webhooks Kupro registered when the token still allows it, and lists those pasted by hand.

## Acceptance criteria

- [x] D1 and D2 decided and recorded here, the GitLab tier rule included.
- [ ] A merge request on gitlab.com naming `KUP-12` shows on the issue and moves it like a GitHub pull request.
- [ ] A Free project on gitlab.com works with a webhook pasted by hand, and Kupro stores no token for it.
- [ ] A self-managed server on a public address works with the same flow.
- [ ] A wrong token is refused.

## Testing

- Integration: recorded GitLab webhook payloads replayed, connect and disconnect against a recorded GitLab API.
- A live run against a gitlab.com sandbox group (manual step).
