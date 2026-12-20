---
title: 'Task 039: Safe delivery — merge gate, full parallel E2E, automatic rollback'
description: >-
  Build ADR-023: merge gate, a flow list with E2E for every flow (web, CLI, MCP) running sharded and fully parallel in
  under five minutes, migration lint and the N-1 rollback test, and CD that smoke-tests, bakes and rolls back by itself.
status: 'Done'
phase: 0
depends_on: ['001']
purpose: 'Implementation spec for task 039.'
---

# Task 039: Safe delivery — merge gate, full parallel E2E, automatic rollback

## TL;DR

- Decisions are in [ADR-023](../../docs/adr/ADR-023-safe-delivery.md); this file is the build order and the checklist.
- Parts A to C work today, before production exists. Part D is built; its secrets and the drill need
  [task 013](013-deploy.md) live.
- Done when merging to main needs no further human step: the release lands, or it is rolled back and reverted.

## Part A — E2E: isolated, parallel, sharded

- [x] E2E realm seeds `e2e-1` … `e2e-8` (`Realms/kupro-users-1.json`, password `e2e`, `KUPRO_E2E_PASSWORD` to
      override); `auth.setup.ts` signs each in once and writes `.auth/user-<n>.json`; the fixture in `fixtures.ts`
      picks the file by `parallelIndex`, which stays the same when a worker restarts. A dev Keycloak imports the users
      only on a fresh `kupro-keycloak-data` volume.
- [x] `signInToProject` creates a fresh project per test (unique name); per-worker workspace. Paging and screenshot
      specs seed data through the API.
- [x] `fullyParallel: true`, workers from CPU count; the suite passes `--repeat-each=5` locally with no failures:
      138 passed on 2026-12-05 (compose stack, 4 workers; the README screenshot specs skip). The repeats needed a higher
      `Beta:WaitlistRequestsPerHour` in the E2E stack (every test posts from one address), a project key of its own for
      each import (a CSV's key comes from the source) and an exact title count after search (it also matches similar
      titles).
- [x] `e2e.yml` split into a build job (`docker save` of api, keycloak, postgres, web as an artifact) and a 4-way shard
      matrix, each with its own compose stack; blob reports merged into one HTML report.
- [x] Wall clock from E2E start to report ≤ 5 minutes on a cached run: 4 min 10 s on 2026-11-29 (images 2 min 13 s,
      then 4 shards of about 1 min 45 s each, 13 tests in about 20 s per shard; the merge 9 s).
- [x] Retry-only passes listed in the job summary (`summary-reporter.ts`); `@quarantine` tag runs but does not block.
      The check to require is `CI result` in `ci.yml`, which also lets CI skip the jobs a change doesn't need
      (`scripts/ci-changes.sh`; a docs-only PR runs none).

## Part B — Every flow covered

- [x] `tests/e2e/flows.ts` lists the flows; `bun run flows:check` fails when a flow has no `@flow:<id>` test. Runs in CI
      (the images job).
- [x] Specs for at least these flows (existing ones tagged, the rest new). Not in the product, so not listed: project
      rename and archive, and issue delete (Canceled stands in for it); each joins `flows.ts` with its feature. The
      stack has S3 storage (ADR-023 IMP-006) for attachments, exports and imports, and e2e.yml builds the CLI:

| Area | Flows |
|---|---|
| Account | sign in, sign out, onboarding (create workspace), switch language EN/DA |
| Projects | create, rename, archive |
| Issues | create (dialog, `C`), edit fields, change state, board drag, sub-issues, relations, delete |
| Views | list, board, paging, filters, command palette, search |
| Collaboration | comments, attachments, activity feed, realtime (two browser contexts) |
| Planning | sprint plan, sprint close with split carry-over, burndown, delivery plan |
| Members | invite, role change, billing access, guest |
| Time | log time, week timesheet, close-with-time, Team time export |
| Data | workspace export, CSV import, snapshot import |
| Meeting | meeting agent flow (as today) |
| Agents | API token create/revoke; CLI sign-in with token, issue create/list/update; MCP list tools, create and update an issue |
| Beta (task 040) | operator: waitlist filters, invite an email, void, log; confirm the waitlist and accept a beta invite (links read from Mailpit) |

- [x] `ai-hours` (task 043): asking for more AI hours and the operator's grant need `Beta:InviteOnly` and a metered
      AI route, so it runs on a fifth runner, the beta stack (`compose.beta.yaml`, ADR-023 IMP-009), with a stand-in
      for the AI vendor (`fake-ai.ts`).
- [x] `@smoke` on the flows that must work in production: sign in, open project, create and edit an issue, board,
      search, log time, CLI and MCP issue create.

## Part C — Rollback-compatible releases

- [x] Migration lint (`MigrationLintTests`, from migrations after 2026-11-28): drop/rename table or column, or nullable →
      non-null without default, fails unless the migration has `// contract: <PR>`. Documented in CONTRIBUTING.md.
- [x] N-1 shard (the `previous` job in `e2e.yml`): migrations from this commit, then API and web of `LAST_GOOD_TAG`, then `@smoke`. Skipped while
      `LAST_GOOD_TAG` is unset.
- [x] Merge gate: ruleset on main with `CI result` required and branches up to date (in place), auto-merge on: the
      go-live kit's `github` turns it on, or `gh api -X PATCH repos/NielsPilgaard/Kupro -F allow_auto_merge=true
      -F allow_update_branch=true`. Keep the `merge_group` triggers: they are used once the repo moves to an organization and gets the
      merge queue (ADR-023 §1).

## Part D — CD with automatic rollback (needs 013)

- [x] `cd.yml`: read `LAST_GOOD_TAG`, deploy, wait for version (`scripts/deploy-wait.sh`), smoke (`KUPRO_SMOKE_*`
      secrets), bake (`scripts/deploy-bake.mjs`, 10 min, thresholds in `infrastructure/observability/deploy-gates.yaml`),
      promote by setting `LAST_GOOD_TAG` (`DEPLOY_BOT_TOKEN`). Smoke and bake are skipped with a warning until their
      secrets exist (ADR-023 IMP-008). The bake was checked against a fake Grafana for each gate and for Grafana down.
- [x] Rollback step on failure: `deploy.mjs` with `LAST_GOOD_TAG` and `KEYCLOAK_TAG` = the failed tag (Keycloak,
      Postgres and the backup agent stay), wait for version, that release's own smoke tests, fail the run.
- [x] Revert PR for the commits since `LAST_GOOD_TAG` with auto-merge, and an issue with the failed step and Grafana
      links (`scripts/deploy-failed.sh`; dry-run against a local repository with a stubbed `gh`).
- [x] Rollback failure sends a critical alert through Grafana's `kupro-email` contact point (`scripts/deploy-alert.mjs`,
      ADR-023 IMP-007).
- [x] Synthetic smoke user and workspace in the production realm: the go-live kit's `keycloak` creates the user and
      stores its secrets; its workspace is made by hand (runbook, first deploy step 11). Production smoke runs as that
      one user (`KUPRO_USER`), so `account.spec.ts` signs in as it there.
- Deferred, not needed to close (2026-12-20): smoke workspace flagged internal (no seats billed, out of product
      metrics) and smoke tests clean up. Waits on something to exclude it from (billing, workspace metrics) and a
      project delete ([task 067](../067-delete-project.md), ADR-023 IMP-008).
- [x] Drill: merge a deliberately broken commit (a 500 on one endpoint) and watch it roll back and revert by itself.
      Done by the owner before 2026-12-20; the time to rollback was not recorded.
- [x] [Deploy runbook](../../docs/runbooks/deploy.md) updated: new secrets and variables, rollback behaviour, the drill
      ([Automatic rollback](../../docs/runbooks/deploy.md#automatic-rollback)).

## Manual steps

The main ruleset and auto-merge; before the first deploy, `DEPLOY_BOT_TOKEN` (a fine-grained token: Variables,
Contents, Pull requests, Issues, Workflows), stored by the go-live kit's `github`; after it, the kit's `keycloak` (smoke
user) and `cd` (Grafana token, `GRAFANA_URL`), the smoke user's workspace, and the drill. All in the deploy runbook,
first deploy step 11, and in [manual steps](../manual-steps.md) (go-live 7 and 10).
