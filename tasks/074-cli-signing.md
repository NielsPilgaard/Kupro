---
title: 'Task 074: Signed Windows CLI releases'
description: >-
  Turn on the Windows code signing that task 020 built: buy Azure Artifact Signing, validate the company, set it up and
  tag a signed release. Starts when a signature is worth about $10 a month, for example when company PCs block the
  unsigned kupro.exe. Split out of 020 on 2026-12-20 so 020 can close without it.
status: 'Todo'
phase: 1
depends_on: ['020']
purpose: 'Implementation spec for task 074.'
---

# Task 074: Signed Windows CLI releases

## TL;DR

- The signing step is in the release workflow already (ADR-018 Signing, [task 020](020-cli-distribution.md)); it is
  dormant until the account exists.
- The owner buys and sets up the account ([manual step](manual-steps.md#by-task),
  [runbook](../docs/runbooks/deploy.md#cli-releases)); then an agent tags a new CLI version and checks it.

## Acceptance criteria

- [ ] A signed release: `Get-AuthenticodeSignature` on the installed `kupro.exe` says `Valid`, and it runs on a company
  PC that blocked 0.1.0, after IT allows the publisher as [it-setup.md](../docs/it-setup.md) says.

## Out of scope

- macOS notarization (ADR-018 Signing).
