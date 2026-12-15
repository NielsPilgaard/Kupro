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

## Go-live (task 013)

| # | Step | Why it's manual |
|---|---|---|
| 1 | On an OVHcloud account in an EU subsidiary (France: OVH SAS, as the DPA names), have the VPS (OVHcloud support is asked to move it there) | Support |
| 9 | The PingPuffin check, the smoke test, the backup console and a first drill (runbook steps 8–10) | Outside account; sign-in |
| 10 | Rollback drill: merge a commit that makes an endpoint the smoke tests call return 500; watch CD roll back and the revert PR merge by itself; note the time in task 039 ([runbook](../docs/runbooks/deploy.md#automatic-rollback)) | Merging to production is the owner's call |
| 11 | Last: confirm every value in `notes/production.env` and `notes/go-live.env` is in the password manager (above all `BACKUP_CIPHER_PASS` and the backup S3 keys), then delete both files on every machine, the OVHcloud API token and the personal Scaleway key | Irreversible: without the cipher password no backup can be read |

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
| 020 | The production realm for the CLI | Needs 013 live |
| 020 | The [acceptance criteria](020-cli-distribution.md#acceptance-criteria) checks on clean Windows, macOS and Linux machines | Three machines |
| 020 | Later, when a signature is worth about $10 a month: buy Azure Artifact Signing, validate the company and set it up ([runbook](../docs/runbooks/deploy.md#cli-releases)). Then tag a new CLI version. Until then releases are unsigned | Purchase, company validation |
| 020 | On the PC that blocked `kupro.exe`, find out which rule did it, with the command in [it-setup.md](../docs/it-setup.md#find-out-what-blocked-it) | That PC |
| 022 | The CLA test from a second GitHub account | A second account |
| 055 | Run one Azure DevOps import with Epics as projects against a real organisation, into a workspace you can throw away, and check the projects, keys and parents | A real organisation and its token |
| 022 | The news page: run `claude setup-token`, store the token with `gh secret set CLAUDE_CODE_OAUTH_TOKEN` (paste it at the prompt), then `gh workflow run changelog.yml` and review the PR if it opens one. The Monday run fails until then; renew the token yearly | Needs the owner's Claude login |
| 025–027 | Import sandboxes: an account and a token per source, see [Import sandboxes](#import-sandboxes) | Accounts |
| 026 | Kupro's Trello API key: a Power-Up in Trello's admin portal with the app's URL as allowed origin; store it as `TRELLO_API_KEY` in Dokploy | Account |
| 035 | A second Scaleway account for the end-to-end try | Account |
| 036 | A Scaleway key for the 3-second measurement | Account |
| 015 | Ask syv.ai (Hviske 7, for Danish transcription, ADR-015 IMP-001): price per audio minute; where audio is processed and stored, and by which cloud; retention; whether it trains on customer audio; a DPA; whether `/audio/transcriptions` takes `language` and `prompt`; file size and rate limits. Then a test key into `notes/` | Vendor contact and contract |
| 048 | Record the 71 voice commands in [the recording script](../tests/Kupro.Tests/Voice/corpus/recordings.md) (Danish and English) into `notes/voice-recordings/`; then ask an agent to transcribe them | Recordings |
| 053 | Once the new landing page is live, upload the new [LinkedIn cover](../docs/images/linkedin-banner.png) on the company page | Sign-in; after PR #105 |
| 059 | Legal review of voice reports: the consent text and the privacy page wording (EN, DA) and the four questions in [voice-report-consent.md](../docs/voice-report-consent.md#for-the-reviewer). Then an agent puts the wording on the privacy page | Sign-off |
| 059 | After the review, and before turning it on: tell workspace Owners about voice reports and the switch under Workspace settings → AI. Then set `VOICE_REPORTS_ENABLED=true` in Dokploy and redeploy ([runbook](../docs/runbooks/deploy.md)) | Talking to customers; production |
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
- **Secret rotation**: several secrets apply only on first start; rotate as the
  [runbook](../docs/runbooks/deploy.md#environment-variables) says.
