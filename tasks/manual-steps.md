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
- Go-live first, in order ([deploy runbook](../docs/runbooks/deploy.md), the go-live kit), then the rest by task.
- Commands are `node scripts/go-live/go-live.mjs <step>`.

## Go-live (task 013)

| # | Step | Why it's manual |
|---|---|---|
| 1 | On an OVHcloud account in an EU subsidiary (France: OVH SAS, as the DPA names), have the VPS (OVHcloud support is asked to move it there) and buy an OVHcloud MX Plan for the external domain kupro.dk (Web Cloud → Emails → Order) | Purchases; support |
| 2 | `init`, then fill in the TODOs in `notes/go-live.env` (it prints where the OVHcloud token and Scaleway key come from) | Credentials only the owner can create |
| 3 | `vps`, then within minutes open the tunnel it prints and create the Dokploy admin and an API key | The first visitor gets the admin account |
| 4 | Copy `notes/production.env` (written by `vps`) to the password manager | The backup encryption password can't be recovered |
| 5 | `storage`, `email`, `mailbox` (stores the printed password), `dns`; add the printed records at one.com and rerun `dns` until all resolve | one.com has no API |
| 6 | `dokploy` twice (panel domain first), then `github` | Scripted; the second run needs the HTTPS panel |
| 7 | Make the GHCR packages public: github.com → Packages → each `kupro-*` → Settings → Change visibility | No API for package visibility |
| 8 | First deploy: merge to main, or run `cd.yml`. Not before the VPS is on an EU OVHcloud contract (step 1): a deploy makes the site and waitlist public | Waits on OVHcloud |
| 9 | Sign up at https://app.kupro.dk, then `keycloak`; set the password and 2FA; then `keycloak --delete-bootstrap` | Gives the owner the operator role |
| 10 | elmah.io heartbeats, the PingPuffin check, the smoke test (runbook steps 8–10) | Outside accounts |

## By task

| Task | Step | Why it's manual |
|---|---|---|
| 015 | The meeting agent's accuracy check and a trial in a real meeting | Recorded standups |
| 020 | The public CLI download bucket, a first release, the production realm | Needs 013 live |
| 022 | The CLA test from a second GitHub account; the repository's social preview image | A second account; no API for the image |
| 022 | The news page: run `claude setup-token`, store the token with `gh secret set CLAUDE_CODE_OAUTH_TOKEN` (paste it at the prompt), then `gh workflow run changelog.yml` and review the PR if it opens one. The Monday run fails until then; renew the token yearly | Needs the owner's Claude login |
| 023 | Three official product marks for the import page | Licensing |
| 024–027, 034 | Sandbox accounts (Jira, Azure DevOps, Linear, Trello, GitHub, Monday, YouTrack) for recorded fixtures and live runs | Accounts |
| 035 | A second Scaleway account for the end-to-end try; the legal review | Account; legal |
| 036 | A Scaleway key for the 3-second measurement | Account |
| 039 | Auto-merge on: the kit's `github`, or `gh api -X PATCH repos/NielsPilgaard/Kupro -F allow_auto_merge=true -F allow_update_branch=true` | Repository setting |
