---
title: 'Task 044: Email outbox'
description: >-
  Every email the API sends goes through an outbox table in Postgres, written in the same transaction as the change it
  is about, sent right after the commit and retried by a background job. A crash or an SMTP outage no longer loses an
  invite, a confirmation, a warning or an hours decision. Implements ADR-025.
status: 'In progress'
phase: 1
depends_on: []
purpose: 'Implementation spec for task 044.'
---

# Task 044: Email outbox

## TL;DR

- **Why**: the API sent mail after saving, and only logged a failure. A restart between the two, or a short SMTP
  outage, lost the email for good. Found in task 043's review: an hours grant could be saved and never told.
- **What**: [ADR-025](../docs/adr/ADR-025-email-outbox.md). Table `email_outbox`, `EmailOutbox` to stage and send,
  `EmailOutboxJob` to retry, metrics, an alert and a dashboard panel.
- **Where**: `Features/Email/`, and every place that sends mail: beta invites and waitlist confirmations, member
  invites, the 80 % and 100 % warnings, rejected AI keys, import and export notices, hours requests and decisions.
- **Not**: HTML mail, templates, a screen for dead emails (ADR-025 "Not now").

## Scope

- Migration for `email_outbox`, with indexes on `next_attempt_at` (due rows) and `dead_at` (cleanup).
- `EmailOutbox` (scoped): `Add` stages an encrypted row in the caller's context; `SendAsync` claims and sends staged
  rows after the commit and records a failure on the row.
- `EmailOutboxJob`: due rows every 30 seconds, backoff 1, 2, 4 … 60 minutes, dead after a day, dead rows deleted after
  7 days.
- Each send site stages its email inside the transaction of its change. Conditional claims that were committed on
  their own (the 100 % warning, a rejected key) move into a transaction with the email.
- Metrics `kupro.email.sent`, `kupro.email.failed`, `kupro.email.dead`, gauge `kupro.email.waiting`; alerts "Kupro
  email not going out" and "Kupro email given up"; an Email row on the Service health dashboard.
- Runbook: how to see waiting and dead emails.

## Acceptance

- An email is written only if its change commits: a rolled-back change leaves no row.
- An email whose first send fails is sent by the job later, once.
- Two senders claiming the same row send it once.
- A body is encrypted in the table when key storage is configured.
- A sent row is gone; a dead row has no body.
- The existing email tests pass unchanged: mail still arrives before the request returns.

## Progress

- **2026-12-05**: ADR-025 accepted with the owner (Postgres, same transaction). Built.
