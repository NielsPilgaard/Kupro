---
title: 'Manual steps'
description: >-
  Everything waiting on a person: accounts, purchases, console clicks, approvals and recordings that an agent can't
  do. In order for go-live, then by task. Public: no secrets, keys, passwords or personal data, ever.
status: 'Living'
purpose: 'The one checklist of work only the owner can do, shared by every session and machine.'
---

# Manual steps

## TL;DR

- Steps only a person can do. Agents add a row when they hit one, and remove it once the owner says it is done.
- **Public**: never write a secret, key, password, token or personal data here. Secrets live in `notes/` (gitignored)
  and the password manager.
- Go-live first, in order ([deploy runbook](../docs/runbooks/deploy.md), the go-live kit), then before the first external
  user, by task, and before charging.
- This is the only checklist: `notes/` is gitignored and differs between machines, so no step is tracked only there
  unless it has to stay private.
- Commands are `node scripts/go-live/go-live.mjs <step>`.

## Go-live (task 013, Done; one step left)

| # | Step | Why it's manual |
|---|---|---|
| 1 | On an OVHcloud account in an EU subsidiary (France: OVH SAS, as the DPA names), have the VPS (OVHcloud support is asked to move it there) | Support |

## Before the first external user

| Step | Why it's manual |
|---|---|
| Rehearse a restore on the VPS through the backup console: restore, go live, check the app, switch back ([restore runbook](../docs/runbooks/restore.md)). Log the time as the first manual drill; repeat every quarter | Production sign-in |
| **E2**: legal pages: the English text is approved. Read the Danish text (`site/src/legal/da/`, the same content); on the day Kupro goes public, set the date (YYYY-MM-DD) in `site/src/legal/date.ts`; after the first deploy, check the cookie names and lifetimes on the cookie page in the browser (they depend on Keycloak) | Sign-off |
| Data processing agreements with the sub-processors in the [vendor register](../docs/adr/ADR-006-eu-vendor-policy.md#vendor-register), and the published sub-processor list | Contracts |

## By task

| Task | Step | Why it's manual |
|---|---|---|
| 015 | Record 10 short standups (5 Danish, 5 English) with issue keys and people's names, with everyone's permission; give an agent the files | Recordings |
| 015 | Try the meeting agent in one in-person meeting and one Teams call (**Add call audio** in Chrome or Edge, headphones on); note what it missed | Real meetings |
| 020 | The [acceptance criteria](020-cli-distribution.md#acceptance-criteria) checks on clean Windows, macOS and Linux machines | Three machines |
| — | Once [#188](https://github.com/NielsPilgaard/Kupro/pull/188) is merged: automatic emails come from `contact@` in production. In Dokploy, set `EMAIL_FROM=Kupro <no-reply@kupro.dk>` and `EMAIL_REPLY_TO=Kupro <contact@kupro.dk>` (the emails you sign come from the second). Do the same in `notes/production.env` on the machine that has it, then redeploy ([runbook](../docs/runbooks/deploy.md#environment-variables)) | Production |
| — | Before [#188](https://github.com/NielsPilgaard/Kupro/pull/188) is merged: in the production Keycloak, realm `kupro` → Realm settings → Login, turn **Verify email** on. Invites only open for a verified address, so without it a new person who follows an invite email can't join. Accounts with an unverified address are asked to verify at their next sign-in | Production sign-in |
| 074 | When a signature is worth about $10 a month: buy Azure Artifact Signing, validate the company and set it up ([runbook](../docs/runbooks/deploy.md#cli-releases)). Then tag a new CLI version. Until then releases are unsigned | Purchase, company validation |
| 047 | Keep feedback reports away from agents hosted outside the EU ([ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md)). The owner's Claude Code hides the feedback projects through a hook since 2026-12-24, and pi has a Scaleway-only profile. Left: make a Scaleway key with Generative APIs permissions only for pi; set up the same hook on any other machine or agent client that can reach the workspace | Key |
| 047 | Turn on Kupro's own feedback button: describe it on the privacy page (screenshots of a person's workspace reach us, the unblurred one our Owners; a report is kept until its issue is deleted; we email the reporter about its status, and every email has a stop link; since [task 079](079-feedback-notifications.md), we also email the addresses a site's Owners add, after each confirms, with each new report's site, reference, a short plain-text quote of its first line and a link to the issue in Kupro, and never the screenshot) and have that reviewed (drafted 2026-12-24 in EN and DA, `site/src/legal/`); add the app's address as a site in the operator workspace's Settings → Feedback; put its key in `FEEDBACK_KEY` in Dokploy (set 2026-12-24) and redeploy ([runbook](../docs/runbooks/deploy.md#environment-variables)) | Legal review; production |
| 076 | Register the Kupro GitHub App with read access to contents, pull requests and metadata, and store its private key and webhook secret in Dokploy ([task](076-github-integration.md#scope)) | Account |
| 078 | Contact Herodesk: a public API with a token, reading a ticket, adding an internal note, webhooks, an app or sidebar system, and interest in a partnership ([Research](078-helpdesk-integrations.md#research-before-building)) | Contact |
| 094 | Pick how the file list on an issue looks, from the clickable prototypes ([task](094-large-import-gaps.md#scope)) | Owner's decision |
| 025–027 | Import sandboxes: an account and a token per source, see [Import sandboxes](#import-sandboxes) | Accounts |
| 026 | Kupro's Trello API key: a Power-Up in Trello's admin portal with the app's URL as allowed origin; store it as `TRELLO_API_KEY` in Dokploy | Account |
| 035 | A second Scaleway account for the end-to-end try | Account |
| 048 | Record the 71 voice commands in [the recording script](../tests/Kupro.Tests/Voice/corpus/recordings.md) (Danish and English) into `notes/voice-recordings/`; then ask an agent to transcribe them | Recordings |
| — | Viewer service accounts in Grafana Cloud and, once live, the self-hosted Grafana, as environment variables on each machine agents run on ([how](../infrastructure/observability/README.md#querying-from-an-agent)) | Sign-in; per machine |

### Import sandboxes

For the recorded fixtures and live runs of tasks 025–027. You make the account and the token; the agent seeds
the data (each task's Sandbox paragraph, `scripts/import-sandboxes/`) through the API, records the fixtures and does the
live run. Do one source at a time: put the token in `notes/<source>-sandbox.env` (gitignored) and tell the agent. Never
paste a token in chat or in this file. Write access is only for seeding; the import itself only reads. Revoke the token
once the source's tasks are Done.

| Source | Create | Token |
|---|---|---|
| GitHub (027) | A free organisation with issue types on, and one repository | Fine-grained, that repository only: Issues, Pull requests and Contents read and write |
| Azure DevOps (025) | A free organisation | A PAT with Work Items read and write, and Project and Team read, write and manage |
| Linear (026) | A free workspace | A personal API key |
| Trello (026) | A free workspace with one board | An API key (from a Power-Up) and a token made with it |
| YouTrack (027) | A free Cloud instance | A permanent token |
| Monday (027) | A free trial account (start it just before the run: it expires) | A personal API token |

## Before charging

| Step | Why it's manual |
|---|---|
| A payment vendor account ([ADR-013](../docs/adr/ADR-013-seats-billing.md) OQ-5) | Contract |

## Recurring

- **Realm changes**: an edit to `src/Kupro.AppHost/Realms/kupro-realm.json` also has to be made in the production admin
  console ([open gaps](../docs/runbooks/deploy.md#open-gaps)).
- **Rollback**: automatic after a failed deploy; by hand: Actions → CD → Run workflow with an older `sha-<commit>` tag.
- **`DEPLOY_BOT_TOKEN`**: fine-grained tokens expire; make a new one before it does (same permissions, Workflows
  included) and run `gh secret set DEPLOY_BOT_TOKEN --env production` (paste it at the prompt). Expired: CD fails at
  Promote and opens no revert PR or issue; the release stays live but `LAST_GOOD_TAG` still names the one before. After
  renewing, point it at the live release once its run summary shows smoke and bake ran and passed (they skip while their
  secrets are unset): `gh variable set LAST_GOOD_TAG --body sha-<commit>`.
- **`CLAUDE_CODE_OAUTH_TOKEN`** (the news page's changelog workflow): renew it yearly with `claude setup-token`, then
  `gh secret set CLAUDE_CODE_OAUTH_TOKEN` (paste it at the prompt).
- **Secret rotation**: several secrets apply only on first start; rotate as the
  [runbook](../docs/runbooks/deploy.md#environment-variables) says.
