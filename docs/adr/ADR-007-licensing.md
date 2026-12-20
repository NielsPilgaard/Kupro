---
title: 'ADR-007: Licensing — Open-Core under AGPL-3.0'
status: 'Superseded'
date: '2026-10-03'
authors: 'Niels'
tags: ['licensing', 'business']
supersedes: ''
superseded_by: 'ADR-024'
description: >-
  Core product is AGPL-3.0, copyright Pilgaard Development. Billing, the operator backoffice and enterprise features
  live in an `ee/` folder in this repo under a separate, proprietary license. Contributions require a CLA (CLA.md,
  signed through CLA Assistant Lite) so the owner can keep dual-licensing.
---

# ADR-007: Licensing — Open-Core under AGPL-3.0

## TL;DR

- This repo: AGPL-3.0, except `ee/`.
- `ee/` (decided 2026-11-30): a folder in this repo under its own proprietary license, readable but not free to run
  in production. It holds billing and plans, the trial and free-access lifecycle, the operator backoffice, and later
  SAML/SCIM, audit export and advanced admin. The core builds and runs without it.
- Copyright holder: Pilgaard Development (and its successors, e.g. a future ApS).
- External contributions require the [CLA](../../CLA.md) to preserve dual-licensing rights.

## Status

**Superseded** by [ADR-024](ADR-024-licensing-fsl.md) (2026-11-30): the whole repo moved to the Functional Source
License, with no `ee/` folder.

## Context

Sovereignty buyers value source visibility and the ability to self-host. AGPL prevents closed SaaS forks, but not open
ones: anyone may run the AGPL code as a competing hosted service. Keeping what a hosted business needs (billing,
trials, the operator's tools) and what large customers pay for (SSO provisioning, audit) outside the AGPL makes that
harder, while self-hosters keep a complete issue tracker.

A separate private repo was considered (2026-11-30) and rejected for now: a folder keeps one build, one CI and one PR
per change. The license, not secrecy, protects it.

## Consequences

### Positive

- **POS-001**: Trust and self-host story; community contributions possible.

### Negative

- **NEG-001**: CLA adds friction for contributors.
- **NEG-002**: Must keep a clean boundary between core and `ee/` code.

## Implementation Notes

- **IMP-001**: `LICENSE` holds the unmodified AGPL-3.0 text ([task 022](../../tasks/completed/022-open-source-readiness.md)).
- **IMP-002**: `ee/LICENSE` held the proprietary terms (removed with ADR-024); the root `LICENSE` stays unmodified and the README's License
  section says which folder is not AGPL. Everything outside `ee/` is AGPL.
- **IMP-003**: The CLA is adapted from the Apache Individual CLA: a non-exclusive copyright and patent license to
  Pilgaard Development and its successors, including the right to relicense, so contributors keep their copyright.
- **IMP-004**: CLA Assistant Lite (`.github/workflows/cla.yml`) collects signatures as PR comments and commits them to
  the `cla-signatures` branch. It runs on GitHub Actions, so no new vendor ([ADR-006](ADR-006-eu-vendor-policy.md)).
  The upstream action is archived; it is pinned by SHA and can be replaced by a fork or a small script if it breaks.
- **IMP-005**: The core never depends on `ee/`. It defines seams (for example `IEntitlements`) with defaults that
  mean "unlimited", and `ee/`, which references the core, replaces them. Deleting `ee/` leaves a working AGPL build.
  How hosted Kupro loads `ee/` (a host project in `ee/` that wraps the API, or loading its assembly at startup) is
  [task 040](../../tasks/completed/040-launch-access.md)'s call; its features run only when configured.
- **IMP-006**: A feature goes in `ee/` only if a self-hosted team can do without it. Member status, seat counting,
  roles, export and the AI budget stay in the core ([ADR-022](ADR-022-ai-providers-byok.md) keeps AI connections
  there too).

## Related Decisions

- [ADR-006](ADR-006-eu-vendor-policy.md) — sovereignty positioning
- [ADR-013](ADR-013-seats-billing.md) — what billing code is in `ee/` (OQ-3)
