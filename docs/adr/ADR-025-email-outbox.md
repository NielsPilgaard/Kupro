---
title: 'ADR-025: Transactional email outbox in Postgres'
status: 'Accepted'
date: '2026-12-05'
authors: 'Niels'
tags: ['email', 'reliability', 'data']
supersedes: ''
superseded_by: ''
description: >-
  Every email the API sends is first written to an outbox table in Postgres, in the same transaction as the change that
  causes it, then sent right after the commit. A background worker retries what didn't go out, with a lease so several
  API instances never send one twice. Bodies are encrypted at rest; a sent email's row is deleted.
---

# ADR-025: Transactional email outbox in Postgres

## TL;DR

- **Rule**: an email is a row in `email_outbox`, added to the same `SaveChanges` or transaction as the change it is
  about. The change and its email are committed together or not at all. Nothing calls the SMTP sender directly.
- **Sending**: right after the commit, the code that made the change sends its rows at once, so an email arrives as
  fast as before. A row that fails, or whose process died before sending it, is picked up by `EmailOutboxJob`.
- **Retries**: 1, 2, 4 … minutes, at most an hour apart. A row still failing a day after it was written is given up
  ("dead"), logged, counted, and its body is wiped.
- **One send per row**: a row is claimed with a short lease (`locked_until`) by a conditional `UPDATE`; the job takes
  rows with `FOR UPDATE SKIP LOCKED`. Delivery is at least once: a crash after the SMTP send and before the delete
  sends that email again. Rare, and harmless for these emails.
- **At rest**: the body is encrypted with ASP.NET Data Protection (keys in the key bucket, as in
  [ADR-019](ADR-019-import.md)), so a database dump or backup alone holds no invite or confirmation link. A sent row is
  deleted; a dead one keeps only recipient, subject, kind and error, for 7 days.
- **Clock**: scheduling uses the database's `now()`, not the app clock.

## Context

Until now the API sent mail inline, after the change was saved, and logged a failure. Two gaps:

- A crash or restart between the commit and the send loses the email for good: a grant nobody hears about, an invite
  that never arrives, an 80 % warning that is claimed in the database but never sent.
- A short SMTP outage loses every email sent during it. Each caller caught the error and moved on; nothing retried.

Volume is small: invites, confirmations, warnings, export and import notices, hours decisions. Tens a day.

## Decision

### Where the queue lives

In Postgres, in the main database. The outbox row and the change share one transaction, which no external queue can
give without a second commit protocol. It adds no vendor ([ADR-006](ADR-006-eu-vendor-policy.md)) and no service to
run or back up. Postgres's row locks and `SKIP LOCKED` are all the queue needs at this volume.

### Table `email_outbox`

| Column | Meaning |
|---|---|
| `id` | UUIDv7 |
| `kind` | What the email is, e.g. `beta-invite`, `hours-decision`: for logs, metrics and the dead-letter query |
| `to`, `subject` | Plain text |
| `body` | Encrypted with purpose `Kupro.Email.Outbox` and the row id; plain text only without key storage (local, self-hosted without a key bucket). Wiped when the row dies |
| `created_at`, `next_attempt_at`, `locked_until` | Database time. `next_attempt_at` starts a minute after `created_at`, so the job leaves a fresh row to the request that wrote it |
| `attempts`, `last_error` | The error is the exception's type and message, cut short, never the body |
| `dead_at` | Given up. Deleted 7 days later |

Not tenant-owned: it is Kupro's mail queue, not workspace content, and is not in the workspace export.

### Sending

- `EmailOutbox.Add(db, message, kind)` stages a row in the caller's context.
- After the commit, `EmailOutbox.SendAsync(rows)` claims and sends those rows now. It never throws: a failure is
  recorded on the row for the job. It ignores the caller's cancellation, since the change is already committed.
- `EmailOutboxJob` wakes every 30 seconds, claims up to 20 due rows and sends them, then deletes the rows that are
  older than 7 days and dead.
- A row that can't be decrypted (its key is gone) dies at once.

### Observability ([ADR-014](ADR-014-observability.md))

Counters `kupro.email.sent`, `kupro.email.failed` and `kupro.email.dead` by `kind`, and the gauge
`kupro.email.waiting`: rows not sent within 5 minutes of being written. Two alerts: "Kupro email not going out" when
rows have been waiting for 30 minutes, and "Kupro email given up" when one dies. An Email row on the Service health
dashboard shows both.

## Consequences

- Each place that sends mail builds its messages inside its transaction. Code that claimed something with a
  conditional update and then emailed (the 80 % warning, a rejected AI key) now does both in one transaction.
- Tests see the same behaviour as before: the email is sent before the request returns.
- An SMTP outage delays mail instead of losing it, and an operator sees it on the dashboard.
- `IEmailSender` stays the transport; only the outbox calls it.

## Not now

- Deduplication keys: every caller already claims its email with a conditional update or a state change.
- HTML mail, templates, per-person email settings.
- A screen for dead emails: the dashboard and a SQL query in the runbook are enough at this volume.
