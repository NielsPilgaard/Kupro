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
| 1 | On an OVHcloud account in an EU subsidiary (France: OVH SAS, as the DPA names), have the VPS (OVHcloud support is asked to move it there) and create contact@kupro.dk on the Zimbra Starter account (Web Cloud → Emails) | Purchases; support |
| 2 | `init`, then fill in the TODOs in `notes/go-live.env` (it prints where the OVHcloud token and Scaleway key come from), including `DEPLOY_BOT_TOKEN`: a fine-grained GitHub token for this repository only with Variables, Contents, Pull requests, Issues and Workflows (read and write; a revert can touch `.github/workflows/`), so CD can promote from the first deploy | Credentials only the owner can create |
| 3 | `vps`, then within minutes open the tunnel it prints and create the Dokploy admin and an API key | The first visitor gets the admin account |
| 4 | Copy `notes/production.env` (written by `vps`) to the password manager | The backup encryption password can't be recovered |
| 5 | `storage`, `email`, `dns`; add the printed records at one.com and rerun `dns` until all resolve | one.com has no API |
| 6 | `dokploy` twice (panel domain first), then `github` | Scripted; the second run needs the HTTPS panel |
| 7 | Make the GHCR packages public: github.com → Packages → each `kupro-*` → Settings → Change visibility | No API for package visibility |
| 8 | First deploy: `gh variable set DEPLOY_ENABLED --body true`, then merge to main; or run `cd.yml`. Not before the VPS is on an EU OVHcloud contract (step 1): a deploy makes the site and waitlist public | Waits on OVHcloud |
| 9 | Sign up at https://app.kupro.dk, then `keycloak` (it also creates CD's smoke user smoke@kupro.dk and stores its password in GitHub); set the password and 2FA; then `keycloak --delete-bootstrap` | Gives the owner the operator role |
| 10 | Automatic rollback (task 039, [runbook](../docs/runbooks/deploy.md#first-deploy-once-per-environment) step 11): run `cd`. Sign in as smoke@kupro.dk in a private window, open a beta invite link (operator backoffice → invite your own address → the link in the email) and create the workspace **Kupro smoke**. Run `cd.yml` by hand with the live tag and check that the smoke tests and the bake ran | Token and sign-in only the owner can do |
| 11 | An elmah.io log, key and four heartbeats (runbook, Backups step 3): fill in the `ELMAHIO_*` values in `notes/production.env`, rerun `dokploy`, redeploy | Outside account |
| 12 | `check --test-email` and confirm the mail arrives; change Grafana's `admin` password (runbook step 7) | Mailbox; sign-in |
| 13 | The PingPuffin check, the smoke test, the backup console and a first drill (runbook steps 8–10) | Outside account; sign-in |
| 14 | Rollback drill: merge a commit that makes an endpoint the smoke tests call return 500; watch CD roll back and the revert PR merge by itself; note the time in task 039 ([runbook](../docs/runbooks/deploy.md#automatic-rollback)) | Merging to production is the owner's call |
| 15 | Last: confirm every value in `notes/production.env` and `notes/go-live.env` is in the password manager (above all `BACKUP_CIPHER_PASS` and the backup S3 keys), then delete both files on every machine, the OVHcloud API token and the personal Scaleway key | Irreversible: without the cipher password no backup can be read |

## Before the first external user

| Step | Why it's manual |
|---|---|
| Rehearse a restore on the VPS through the backup console: restore, go live, check the app, switch back ([restore runbook](../docs/runbooks/restore.md)). Log the time as the first manual drill; repeat every quarter | Production sign-in |
| **E2**: legal pages (`site/src/legal/en/`, ready for sign-off): read the five pages and approve them; on the day Kupro goes public, set the date in `site/src/legal/date.ts`; after the first deploy, check the cookie names and lifetimes on the cookie page in the browser (they depend on Keycloak); then the Danish text in `site/src/legal/da/` | Sign-off |
| Data processing agreements with the sub-processors in the [vendor register](../docs/adr/ADR-006-eu-vendor-policy.md#vendor-register), and the published sub-processor list | Contracts |

## By task

| Task | Step | Why it's manual |
|---|---|---|
| 015 | Record 10 short standups (5 Danish, 5 English) with issue keys and people's names, with everyone's permission; give an agent the files | Recordings |
| 015 | Try the meeting agent in one in-person meeting and one Teams call (**Add call audio** in Chrome or Edge, headphones on); note what it missed | Real meetings |
| 020 | The public CLI download bucket, a first release (tag `cli-v0.1.0`), the production realm | Needs 013 live |
| 020 | The [acceptance criteria](020-cli-distribution.md#acceptance-criteria) checks on clean Windows, macOS and Linux machines | Three machines |
| 022 | The CLA test from a second GitHub account | A second account |
| 022 | The news page: run `claude setup-token`, store the token with `gh secret set CLAUDE_CODE_OAUTH_TOKEN` (paste it at the prompt), then `gh workflow run changelog.yml` and review the PR if it opens one. The Monday run fails until then; renew the token yearly | Needs the owner's Claude login |
| 023 | Three official product marks for the import page | Licensing |
| 024–027, 034 | Import sandboxes: an account and a token per source, see [Import sandboxes](#import-sandboxes) | Accounts |
| 024 | Run the import wizard against the Jira Cloud sandbox (KCM and KTM) with a new API token, tell the agent what came across, then revoke the token | Owner's account |
| 026 | Kupro's Trello API key: a Power-Up in Trello's admin portal with the app's URL as allowed origin; store it as `TRELLO_API_KEY` in Dokploy | Account |
| 035 | A second Scaleway account for the end-to-end try | Account |
| 036 | A Scaleway key for the 3-second measurement | Account |
| 039 | Auto-merge on: the kit's `github`, or `gh api -X PATCH repos/NielsPilgaard/Kupro -F allow_auto_merge=true -F allow_update_branch=true` | Repository setting |
| — | Viewer service accounts in Grafana Cloud and, once live, the self-hosted Grafana, as environment variables on each machine agents run on ([how](../infrastructure/observability/README.md#querying-from-an-agent)) | Sign-in; per machine |

### Import sandboxes

For the recorded fixtures and live runs of tasks 024–027 and 034. You make the account and the token; the agent seeds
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
