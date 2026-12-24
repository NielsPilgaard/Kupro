---
title: 'ADR-006: EU Vendor Policy'
status: 'Accepted'
date: '2026-10-03'
authors: 'Niels'
tags: ['sovereignty', 'vendors', 'compliance']
supersedes: ''
superseded_by: ''
description: >-
  All vendors, infrastructure and data processors must be EU-headquartered and under EU jurisdiction. Open-source
  libraries and frameworks of any origin are allowed. Exceptions, none with customer data: GitHub for
  source hosting and CI, Microsoft for signing the Windows CLI.
---

# ADR-006: EU Vendor Policy

## TL;DR

- Anything that processes customer data or runs production = EU company, EU jurisdiction.
- OSS libraries/frameworks: any origin (React, .NET, Keycloak, …).
- Exception: GitHub for source code + Actions (no customer data), and CI tooling that only sees the public source, such as Claude drafting the changelog.
- Exception: Microsoft for signing the Windows CLI, a public binary (no customer data).
- Our own coding agents count too: one hosted outside the EU, such as Claude Code, must not be able to read feedback
  reports or other customer data. Agents that work on feedback run on Scaleway.
- Vendor register below is the source of truth; add a row before adopting a vendor.
- Trackers a customer imports from are not vendors: Kupro only reads from the customer's own account ([ADR-019](ADR-019-import.md)).
- An AI provider a workspace connects with its own key is the customer's processor, not Kupro's vendor. Named
  provider types Kupro offers must still be Chosen in the register below ([ADR-022](ADR-022-ai-providers-byok.md)).

## Status

**Accepted**

## Context

Sovereignty is a core selling point. Customers will ask for a sub-processor list; it must be short and European.

## Vendor register

| Purpose | Vendor | Country | Status |
|---|---|---|---|
| Hosting, object storage | OVHcloud | FR | Chosen |
| Identity | Keycloak (self-hosted OSS) | — | Chosen |
| Subscription billing | Alunta | DK | Chosen — card acquiring via OnPay or QuickPay (DK), **not** Alunta's Stripe option |
| Transactional email | Scaleway Transactional Email | FR | Chosen; Keycloak, Grafana and the API send through its SMTP relay |
| Mailbox (`contact@`; aliases `niels@` and `support@`, which gets replies to the app's emails) | OVHcloud Zimbra Starter | FR | Chosen 2026-12-02, Zimbra instead of MX Plan 2026-12-03: already our hosting vendor, so the sub-processor list stays as it is. Zoho is out (IN) |
| Speech-to-text, LLM (meeting agent) | Scaleway Generative APIs | FR | Chosen, see [ADR-015](ADR-015-meeting-agent-vendors.md) |
| LLM for our own agents that work on feedback reports ([task 047](../../tasks/047-feedback-widget.md)) | Scaleway Generative APIs | FR | Chosen 2026-12-24, through the open-source agent pi. Not Claude Code: a report holds a person's name and a screenshot of their workspace |
| Speech-to-text, Danish (alternative) | syv.ai (Hviske) | DK | Candidate — no public streaming API; per-language routing in [ADR-015](ADR-015-meeting-agent-vendors.md) |
| Code signing (Windows CLI) | Microsoft Azure Artifact Signing | US | Exception (no customer data), not bought yet: gets a hash of the public CLI binary and the company's registration details, see [ADR-018](ADR-018-cli-distribution.md) |
| Source + CI | GitHub | US | Exception (no customer data) |
| Package registry (`@kupro/feedback`) | npm (GitHub) | US | Exception (no customer data): hosts the public widget package only; the script tag is served from Kupro's own domain |
| Logs, traces, metrics | Grafana, Loki, Tempo, Prometheus (self-hosted OSS) | — | Chosen, see [ADR-014](ADR-014-observability.md) |
| External uptime monitoring | PingPuffin | DK | Chosen — probes a public health endpoint only, see [ADR-014](ADR-014-observability.md) |
| Backup heartbeats (dead-man's switch) | Healthchecks.io | LV | Chosen 2026-12-07, instead of elmah.io (its plan allows one heartbeat; we need four) — receives the backup agent's health and a short status text, no customer data, see [ADR-016](ADR-016-postgres-backups.md) |

## Consequences

### Positive

- **POS-001**: Clean sovereignty story; short sub-processor list for DPAs.

### Negative

- **NEG-001**: Fewer turnkey integrations (e.g. Stripe, Sentry SaaS off-limits) — self-host or pick EU alternatives.

## Related Decisions

- [ADR-004](ADR-004-hosting.md) — hosting choice
- [ADR-013](ADR-013-seats-billing.md) — billing model using Alunta
- [ADR-014](ADR-014-observability.md) — self-hosted telemetry, PingPuffin uptime check
- [ADR-019](ADR-019-import.md) — import sources are not vendors
- [ADR-022](ADR-022-ai-providers-byok.md) — workspace AI connections are the customer's processors
- [ADR-016](ADR-016-postgres-backups.md) — Postgres backups, Healthchecks.io heartbeats
- [ADR-017](ADR-017-public-site.md) — the public site: no third-party fonts, analytics or embeds
