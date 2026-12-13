---
title: 'ADR Index'
description: 'Concept → ADR map. Every concept is owned by exactly one ADR.'
status: 'Active'
purpose: 'Lookup table from concept to the ADR that owns it.'
---

# ADR Index

| Concept | ADR | Status |
|---|---|---|
| Agent parity (API / CLI / MCP), feature services as commands | [ADR-001](ADR-001-agent-parity.md) | Accepted |
| Backend stack, controllers, EF Core, PostgreSQL | [ADR-002](ADR-002-backend-stack.md) | Accepted |
| Frontend stack, optimistic updates, component library, TS client codegen (hey-api) | [ADR-003](ADR-003-frontend-stack.md) | Accepted |
| Hosting, deployment, object storage | [ADR-004](ADR-004-hosting.md) | Accepted |
| Authentication, API tokens, MCP OAuth | [ADR-005](ADR-005-auth-keycloak.md) | Accepted |
| EU vendor policy, vendor register | [ADR-006](ADR-006-eu-vendor-policy.md) | Accepted |
| Licensing (FSL-1.1-ALv2, source available), CLA | [ADR-024](ADR-024-licensing-fsl.md) | Accepted |
| Licensing: AGPL core with a proprietary `ee/` folder (superseded by ADR-024) | [ADR-007](ADR-007-licensing.md) | Superseded |
| Work item model: types, hierarchy, states, effort, sprints, relations, milestones, project capacity, project hour budget | [ADR-008](ADR-008-work-item-model.md) | Accepted |
| Multi-tenancy, workspace isolation | [ADR-009](ADR-009-multi-tenancy.md) | Accepted |
| Performance budget and enforcement, workspace cache, search at scale | [ADR-010](ADR-010-performance-budget.md) | Accepted |
| Internationalization (English + Danish) | [ADR-011](ADR-011-i18n.md) | Accepted |
| Local orchestration (Aspire), prod compose generation (`aspire publish`) | [ADR-012](ADR-012-aspire.md) | Accepted |
| Seats, billing unit, member status, guests, agent cap, billing access, private beta and waitlist, trial and free access, operator, meeting agent AI budget | [ADR-013](ADR-013-seats-billing.md) | Proposed |
| Observability: self-hosted Grafana stack, request log, dashboards, alerts, uptime check | [ADR-014](ADR-014-observability.md) | Accepted |
| Meeting agent: speech-to-text and LLM vendors | [ADR-015](ADR-015-meeting-agent-vendors.md) | Accepted |
| Postgres backups, WAL streaming, restore console, A/B data volumes, drills | [ADR-016](ADR-016-postgres-backups.md) | Accepted |
| Public website: Astro static site, EN/DA, domain split (site on apex, app on `app.`) | [ADR-017](ADR-017-public-site.md) | Accepted |
| CLI distribution (install script, binaries in Object Storage), `kupro install mcp`, the Kupro agent skill | [ADR-018](ADR-018-cli-distribution.md) | Accepted |
| Import from other trackers: re-runnable one-way import, snapshot format, mapping, placeholder members, key aliases, changelog replay | [ADR-019](ADR-019-import.md) | Accepted |
| Sprint close outcomes, split carry-over, sprint ledger, burndown and sprint report | [ADR-020](ADR-020-sprint-close-burndown.md) | Accepted |
| Time registration: time entries on work items, who sees what, lock on resolve, 5-year retention, export | [ADR-021](ADR-021-time-registration.md) | Accepted |
| AI provider registry, capability routing, workspace AI connections (bring your own key) | [ADR-022](ADR-022-ai-providers-byok.md) | Accepted |
| Safe delivery: merge gate, E2E flow coverage and parallelism, expand/contract migrations, N-1 test, smoke, bake, automatic rollback | [ADR-023](ADR-023-safe-delivery.md) | Accepted |
| Transactional outbox in Postgres: same transaction as the change, handled after commit, retried, given-up messages kept 30 days for an operator to retry or delete | [ADR-025](ADR-025-outbox.md) | Accepted |
