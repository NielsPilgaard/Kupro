---
title: 'Task 044: Outbox'
description: >-
  Every email the API sends goes through a generic outbox table in Postgres, written in the same transaction as the
  change it is about, sent right after the commit and retried by a background job. One still failing after a day waits
  on the operator page for an operator to retry or delete it. Implements ADR-025.
status: 'Done'
phase: 1
depends_on: []
purpose: 'Implementation spec for task 044.'
---

# Task 044: Outbox

## TL;DR

- **Why**: the API sent mail after saving, and only logged a failure. A restart between the two, or a short SMTP
  outage, lost the email for good. Found in task 043's review: an hours grant could be saved and never told.
- **What**: [ADR-025](../../docs/adr/ADR-025-outbox.md). Table `outbox` with a type per handler (email first),
  `OutboxService` to stage, send and retry, `OutboxJob`, metrics, alerts, a dashboard row, and an **Outbox** view on
  the operator page for given-up messages.
- **Where**: `Features/Outbox/`, `Features/Email/EmailOutbox.cs`, and every place that sends mail: beta invites and
  waitlist confirmations, member invites, the 80 % and 100 % warnings, rejected AI keys, import and export notices,
  hours requests and decisions. The operator page in `web/src/features/operator/`.
- **Not**: showing the email itself to operators, HTML mail, templates (ADR-025 "Not now").

## Scope

- Migration for `outbox`, with indexes on `next_attempt_at` (due rows), `dead_at` (given up) and `created_at`
  (30-day cleanup).
- `OutboxService` (scoped): `Add` stages an encrypted row in the caller's context; `SendAsync` claims and handles staged
  rows after the commit; `SendDueAsync` and `TidyAsync` for the job; `ListDeadAsync`, `RetryAsync`, `DeleteAsync` for
  operators. `IOutboxHandler` per type; `EmailOutbox` and `EmailOutboxHandler` for email.
- `OutboxJob`: due rows every 30 seconds, backoff 1, 2, 4 … 60 minutes, given up after a day, every row deleted 30
  days after it was written.
- Each send site stages its email inside the transaction of its change. Conditional claims that were committed on
  their own (the 100 % warning, a rejected key) move into a transaction with the email.
- Operator API `GET /api/v1/operator/outbox`, `POST …/outbox/retry`, `POST …/outbox/delete` (up to 100 ids), the CLI
  `kupro operator outbox list|retry|delete`, and the `outbox` action on the MCP operator tool (read-only). Retry and
  delete go in the operator log.
- Metrics `kupro.outbox.sent`, `kupro.outbox.failed`, `kupro.outbox.given_up`, gauges `kupro.outbox.waiting` and
  `kupro.outbox.dead`; alerts "Kupro email not going out" and "Kupro email given up"; an Outbox row on the Service
  health dashboard.
- Web: the operator page's Outbox view, from the picked prototype (below): `web/src/features/operator/OutboxView.tsx`.
- Runbook and privacy policy: kept until sent or deleted, 30 days at most.

## UI

Prototypes: [prototypes/outbox/](../../prototypes/outbox/index.html), compare and pick in
[pick.html](../../prototypes/outbox/pick.html). 01 Table (recommended), 02 By reason, 03 Queue. Two questions: whether
operators may see the email itself (recommended: no), and whether Retry sends now (recommended) or puts it back in the
queue.

**Pick** (owner, 2026-12-05): **01 Table**. Q1 show the email: no, metadata only. Q2 retry: sends now and shows what
happened.

## Acceptance

- An email is written only if its change commits: a rolled-back change leaves no row.
- An email whose first send fails is sent by the job later, once.
- Two senders claiming the same row send it once.
- A payload is encrypted in the table when key storage is configured.
- A sent row is gone. One still failing after a day keeps its payload, is left by the job, and is listed for operators
  with why it failed.
- An operator's retry sends it now, or leaves it given up with the new error; a delete removes it unsent. Both are
  logged; only operators may do either.
- Every row is gone 30 days after it was written.
- The existing email tests pass unchanged: mail still arrives before the request returns.

## Progress

- **2026-12-05**: ADR-025 accepted with the owner (Postgres, same transaction). Built for email.
- **2026-12-05**: Made generic, with given-up messages kept for an operator to retry or delete (owner's ask). API,
  CLI, MCP, metrics, alerts built; three prototypes for the Outbox view.
- **2026-12-05**: Owner picked 01 Table. Outbox view built on the operator page, in both languages.
- **2026-12-05**: Review fixes: rows claimed one at a time with a handler deadline inside the lease, unreadable rows
  retried, staged emails dropped on a failed change, waitlist removal clears queued mail. Done. The E2E flow stays a
  gap (`tests/e2e/flows.ts`): the stack can't age an email a day.
