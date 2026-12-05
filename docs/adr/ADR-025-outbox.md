---
title: 'ADR-025: Transactional outbox in Postgres'
status: 'Accepted'
date: '2026-12-05'
authors: 'Niels'
tags: ['email', 'reliability', 'data', 'operator']
supersedes: ''
superseded_by: ''
description: >-
  Work that must happen after a commit and must not be lost (today every email) is first written to an outbox table in
  Postgres, in the same transaction as the change that causes it, then handled right after the commit. A background
  job retries what didn't go out. A message still failing after a day is kept, encrypted, for an operator to retry or
  delete on the operator page; every row is deleted 30 days after it was written.
---

# ADR-025: Transactional outbox in Postgres

## TL;DR

- **Rule**: an email (and later any other after-commit work, such as a webhook) is a row in `outbox`, added to the
  same `SaveChanges` or transaction as the change it is about. The change and its message are committed together or
  not at all. Nothing calls the SMTP sender directly.
- **Generic**: a row has a `type` and a JSON payload; one `IOutboxHandler` per type handles it. Email is the first
  type. Retries, leases, encryption, metrics and the operator view are the same for every type.
- **Handling**: right after the commit, the code that made the change handles its rows at once, so an email arrives
  as fast as before. A row that fails, or whose process died first, is picked up by `OutboxJob`.
- **Retries**: 1, 2, 4 … minutes, at most an hour apart. A row still failing a day after it was written is given up
  ("dead"): logged, counted, alerted, and shown on the operator page under **Outbox**, where an operator retries or
  deletes it. Its payload is kept so a retry can send it.
- **One send per row**: a row is claimed with a short lease (`locked_until`) by a conditional `UPDATE`; the job takes
  rows with `FOR UPDATE SKIP LOCKED`. Delivery is at least once: a crash after the send and before the delete sends
  that message again. Rare, and harmless for these emails.
- **At rest**: the payload is encrypted with ASP.NET Data Protection (keys in the key bucket, as in
  [ADR-019](ADR-019-import.md)), so a database dump or backup alone holds no invite or confirmation link. A handled
  row is deleted. Every row is deleted 30 days after it was written, handled or not.
- **Clock**: scheduling uses the database's `now()`, not the app clock.

## Context

Until now the API sent mail inline, after the change was saved, and logged a failure. Two gaps:

- A crash or restart between the commit and the send loses the email for good: a grant nobody hears about, an invite
  that never arrives, an 80 % warning that is claimed in the database but never sent.
- A short SMTP outage loses every email sent during it. Each caller caught the error and moved on; nothing retried.

Volume is small: invites, confirmations, warnings, export and import notices, hours decisions. Tens a day. More
after-commit work is coming with the same problem: seat counts pushed to the payment provider
([ADR-013](ADR-013-seats-billing.md)), outbound webhooks and the GitHub integration after v1.

## Decision

### Where the queue lives

In Postgres, in the main database. The outbox row and the change share one transaction, which no external queue can
give without a second commit protocol. It adds no vendor ([ADR-006](ADR-006-eu-vendor-policy.md)) and no service to
run or back up. Postgres's row locks and `SKIP LOCKED` are all the queue needs at this volume.

### Table `outbox`

| Column | Meaning |
|---|---|
| `id` | UUIDv7 |
| `type` | Which handler handles it: `email` |
| `kind` | What it is within its type, e.g. `beta-invite`, `hours-decision`: for logs, metrics and the operator |
| `target`, `summary` | Plain text for the operator: the address and the subject |
| `payload` | JSON for the handler. Encrypted with purpose `Kupro.Outbox` and the row id; plain only without key storage (local, self-hosted without a key bucket) |
| `created_at`, `next_attempt_at`, `locked_until` | Database time. `next_attempt_at` starts a minute after `created_at`, so the job leaves a fresh row to the request that wrote it |
| `attempts`, `last_error`, `failure` | The error is the exception's type and message, cut short, never the payload. `failure` sorts it for the operator: `unavailable` (retry once it's back), `rejected` (retrying won't help), `unreadable` (key missing), `other` |
| `dead_at` | Given up: waits for an operator |

Not tenant-owned: it is Kupro's own queue, not workspace content, and is not in the workspace export.

### Handling

- `OutboxService.Add(db, item)` stages a row in the caller's context. `EmailOutbox.Add(db, message, kind)` wraps it
  for email.
- After the commit, `SendAsync(rows)` claims and handles those rows now. It never throws: a failure is recorded on
  the row for the job. It ignores the caller's cancellation, since the change is already committed.
- `OutboxJob` wakes every 30 seconds (`Outbox:PollSeconds`), claims due rows one at a time (up to 20 a pass) and
  handles each, and deletes rows written over 30 days ago and updates the gauges before and after.
- A row that can't be decrypted is `unreadable` and retried like any failure, since a key ring that failed to load
  heals; if its key is really gone, an operator deletes it once it is given up. A row whose type has no handler (written by a
  newer release before a rollback) fails and is retried, so the newer release handles it when it is back.

### Given up: the operator decides

A given-up row keeps its payload and waits on the operator page under **Outbox**, with why it failed and when it will
be deleted. The operator retries it (sends now: a sent row is deleted, one that fails again stays) or deletes it
(never sent, nobody told). Both take up to 100 rows at once, after an outage. Both are in the operator log, with the
kind and outcome but no address. API, CLI (`kupro operator outbox`) and a read-only MCP action; retry and delete are
not MCP tools, as they decide what real people get ([ADR-001](ADR-001-agent-parity.md)). Operators see metadata only,
never the payload.

### Observability ([ADR-014](ADR-014-observability.md))

Counters `kupro.outbox.sent`, `kupro.outbox.failed` and `kupro.outbox.given_up` by `type` and `kind`, and the gauges
`kupro.outbox.waiting` (rows not handled within 5 minutes of being written) and `kupro.outbox.dead` (given-up rows
waiting for an operator). Two alerts: "Kupro email not going out" when rows have been waiting for 30 minutes, and
"Kupro email given up" while any row waits for an operator. An Outbox row on the Service health dashboard shows both.

## Consequences

- Each place that sends mail builds its messages inside its transaction. Code that claimed something with a
  conditional update and then emailed (the 80 % warning, a rejected AI key) now does both in one transaction.
- Tests see the same behaviour as before: the email is sent before the request returns.
- An SMTP outage delays mail instead of losing it; after a day an operator sends it with one action.
- `IEmailSender` stays the transport; only the email handler calls it.
- New after-commit work adds a type and a handler, and gets retries, the operator view and the alerts for free.
- The privacy policy states the limit: kept until sent or deleted, 30 days at most.

## Not now

- Deduplication keys: every caller already claims its message with a conditional update or a state change.
- Showing the payload to operators: metadata only, and an invite link is a secret.
- HTML mail, templates, per-person email settings.
- Reusing one SMTP connection for several emails (a warning to every billing person, a drain after an outage): each
  email opens its own. At tens a day the cost is a connection setup per email; worth it if volume grows, with a
  deadline per batch to keep the lease guarantee.
