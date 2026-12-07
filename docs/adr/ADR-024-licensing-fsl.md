---
title: 'ADR-024: Licensing — Functional Source License (FSL-1.1-ALv2)'
status: 'Accepted'
date: '2026-11-30'
authors: 'Niels'
tags: ['licensing', 'business']
supersedes: 'ADR-007'
superseded_by: ''
description: >-
  The whole repo is under the Functional Source License 1.1 with Apache-2.0 as the future license: anyone may read,
  change, self-host and use Kupro internally, but not sell it as a competing product or service. Each version becomes
  Apache-2.0 two years after it is published. Replaces ADR-007's AGPL core with a proprietary ee/ folder. Contributions
  still need the CLA.
---

# ADR-024: Licensing — Functional Source License (FSL-1.1-ALv2)

## TL;DR

- **License**: the whole repo is [FSL-1.1-ALv2](../../LICENSE), unmodified, from the commit that adds this ADR.
  Copyright holder: Niels Pilgaard Grøndahl, trading as Pilgaard Development (CVR 41249269).
- **Allowed**: reading, changing, contributing, self-hosting, internal use by companies, non-commercial education and
  research, and consulting for a licensee. **Not allowed**: a "Competing Use", meaning offering Kupro, or something
  substantially like it, to others in a commercial product or service.
- **Future license**: each version becomes Apache-2.0 two years after it is published.
- **No `ee/` folder**: billing, trials, the operator backoffice and later enterprise features live in the normal
  codebase. Supersedes [ADR-007](ADR-007-licensing.md).
- **CLA** stays, fixed so contributors license Pilgaard Development only.
- Kupro is "source available", not "open source" (OSI). Public copy says so.

## Status

**Accepted** — 2026-11-30.

## Context

ADR-007 kept the core AGPL and put what a hosted business needs in a proprietary `ee/` folder. Three reviews of that
draft (Danish and EU law, open-source interplay, drafting) found it workable but costly: two licenses in one program,
an AGPL §7 permission for paying customers, separate public and `ee` images so self-hosters don't breach the `ee`
license by running code that is present but switched off, SPDX headers and scanner labels, and an `ee` license text of
our own to maintain under Danish law. And the AGPL core would still allow a competitor to host it and reimplement the
`ee` features.

The goal is narrower: people may learn from the code, contribute and run it for themselves, but not make money by
competing with Kupro. A non-compete, source-available license states exactly that for the whole repo.

## Decision

Use FSL-1.1-ALv2, unmodified, for everything in the repo.

- **Why FSL**: it allows internal use, so self-hosting companies are fine, and forbids only a competing commercial
  product or service. Each version becomes Apache-2.0 after two years, which keeps the sovereignty promise: no team is
  ever locked into a version. It is a published, versioned text (Sentry, Codecov, GitButler use it), so we don't draft
  or maintain a license.
- **Apache-2.0, not MIT, as the future license**: it includes a patent grant.
- **Third-party files** (fonts, vendored code) keep their own licenses.
- **Earlier commits** stay AGPL-3.0: anyone may keep using a version published under the AGPL on its terms. No
  billing, trial or enterprise code was published before the switch.

## Consequences

### Positive

- **POS-001**: One license, one build, one image. Billing and enterprise features need no boundary or loader.
- **POS-002**: A hosted clone is a Competing Use, whether it copies the code or the features built on it.
- **POS-003**: Self-hosters and internal company use stay free, as before.

### Negative

- **NEG-001**: Not OSI open source. Some contributors and buyers prefer AGPL; the two-year Apache-2.0 grant answers
  most of that.
- **NEG-002**: The AGPL versions published before the switch can be forked forever.
- **NEG-003**: The FSL is a US-drafted text. Under Danish law its disclaimer does not cover intent, gross negligence or
  product liability, and it has no governing-law clause. We accept that rather than change a standard text.
- **NEG-004**: Copyright protects code, not features. The "Kupro" trademark is the stronger tool against look-alikes.
- **NEG-005**: Code written mostly by AI may have weak copyright protection in the EU. Keep a record of the human
  design and editing behind the code.

## Alternatives considered

### AGPL core with a proprietary `ee/` folder (ADR-007)

- **ALT-001**: **Rejection reason**: two licenses in one program, separate images, and a license text of our own, while
  the AGPL core can still be hosted by a competitor.

### Elastic License 2.0

- **ALT-002**: **Rejection reason**: never becomes open source, and is less liked by contributors.

### Business Source License 1.1

- **ALT-003**: **Rejection reason**: needs a custom "additional use grant" per project; FSL fixes the same idea in a
  standard text.

### PolyForm Noncommercial

- **ALT-004**: **Rejection reason**: forbids internal use by companies, so teams couldn't self-host.

### MIT or Apache-2.0 now

- **ALT-005**: **Rejection reason**: anyone could sell Kupro as a hosted service.

## Implementation notes

- **IMP-001**: `LICENSE` holds the unmodified FSL-1.1-ALv2 text with the Notice filled in. SPDX identifier:
  `FSL-1.1-ALv2`.
- **IMP-002**: The [CLA](../../CLA.md) grants rights to Pilgaard Development only, which may license contributions
  under the FSL, Apache-2.0 or commercial terms. A workflow (`.github/workflows/cla.yml`) collects signatures as PR
  comments into the `cla-signatures` branch, on `pull_request` and `issue_comment` (GitHub blocks
  `pull_request_target` on public repositories by default), with only the owner, Dependabot and GitHub Actions on the
  allowlist. A coding agent's commits are authored by the person who runs it, who signs; agent bot accounts are not exempt.
  One exception: `claude[bot]`, which opens the changelog workflow's PRs, need not sign as a PR's author when the
  branch is in this repo (only the owner and workflows push there). Its commits are still checked.
- **IMP-003**: Dependency review allows only permissive licenses (an allow list, so a GPL, AGPL or SSPL license
  inside an `AND` expression is caught too): their terms would conflict with the FSL.
  Separate processes we run over the network (Keycloak, the Grafana stack) are not affected.
- **IMP-004**: When an ApS takes over, the copyright and the CLA rights move to it by a written transfer.

## Related decisions

- [ADR-007](ADR-007-licensing.md) — superseded: AGPL core with a proprietary `ee/` folder
- [ADR-006](ADR-006-eu-vendor-policy.md) — sovereignty positioning
- [ADR-013](ADR-013-seats-billing.md) — billing code location (OQ-3)
