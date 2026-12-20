---
title: 'Task 022: Open-source readiness'
description: >-
  Make the public repo usable and contributable: a LICENSE (FSL-1.1-ALv2 since ADR-024), a CLA enforced by a GitHub Actions check,
  CONTRIBUTING, code of conduct, security policy, issue templates, and a README with product screenshots taken from a
  scripted demo workspace.
status: 'Done'
phase: 1
depends_on: []
purpose: 'Implementation spec for task 022.'
---

# Task 022: Open-source readiness

## TL;DR

The repo is public; without a LICENSE nobody could legally use or contribute to it. That file is now in place
(FSL-1.1-ALv2); the CLA check and the README screenshots still need their checks. This task carries out
[ADR-024](../../docs/adr/ADR-024-licensing-fsl.md) (which replaced ADR-007's AGPL-3.0): the license text, a CLA that
keeps commercial licensing possible, and the files a contributor looks for first. The README gets screenshots from a demo workspace that a script can recreate.

## Scope

- **License**: `LICENSE` with the unmodified FSL-1.1-ALv2 text (AGPL-3.0 until ADR-024). Copyright holder: Niels
  Pilgaard Grøndahl, trading as Pilgaard Development.
- **CLA**: `CLA.md`, adapted from the Apache Individual CLA, granting Pilgaard Development and its successors (only)
  a copyright and patent license with the right to relicense. `.github/workflows/cla.yml` (on `pull_request` and
  `issue_comment`; GitHub blocks `pull_request_target` on public repos): a contributor signs by commenting on their first PR, and signatures are stored in this repo's `cla-signatures` branch.
  No new vendor: it runs on GitHub Actions ([ADR-006](../../docs/adr/ADR-006-eu-vendor-policy.md) exception).
- **CONTRIBUTING.md**: dev setup (links to the README), the AGENTS.md rules by link, the `/verify` checks, Conventional
  Commits, issue first for anything bigger than a small fix, AI-assisted PRs welcome when checked and understood.
- **CODE_OF_CONDUCT.md**: Contributor Covenant 2.1.
- **SECURITY.md**: report through GitHub private vulnerability reporting.
- **Issue templates**: bug and feature forms; blank issues off; security reports routed to the advisory form.
- **Repo settings** (manual or `gh api`): private vulnerability reporting on, wiki off, discussions stay off.
- **Demo seed**: `scripts/demo-seed.ps1` creates a fictional workspace through the `kupro` CLI (projects, epics,
  features, about 20 issues, a sprint) so screenshots can be retaken when the UI changes.
- **Screenshots**: board and delivery plan, light and dark, in `docs/images/`.
- **README**: logo, pitch, screenshots, features, quickstart, connect an agent, self-hosting (possible, unsupported, a
  hosted version is planned), contributing, license.

## Acceptance criteria

- [x] The repo's `LICENSE` is the FSL-1.1-ALv2 text (GitHub may show it as "Other"; the API reports `NOASSERTION`).
- [x] (Dropped by the owner, 2026-12-20: the CLA bot's own tests cover it.) A PR from an account that has not signed fails the CLA check; after the signing comment it passes, and the
  signature is committed to `cla-signatures`. The owner and bots are not asked to sign.
- [x] The README renders on GitHub in light and dark mode with the right logo and screenshots.
- [x] `scripts/demo-seed.ps1` against a fresh `aspire run` produces the workspace shown in the screenshots.
- [x] GitHub's community profile (Insights → Community standards) is complete: 100 % on 2026-12-04.

## Out of scope

- A supported self-hosting package (still out of v1, [product.md](../../docs/product.md)).
- Trademark registration or a trademark policy.
- Moving issue tracking from GitHub Issues to a Kupro instance.
