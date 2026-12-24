---
title: 'Task 081: Deploys without downtime'
description: >-
  Every deploy recreates the API and web containers, so for a few seconds the app answers 404 or nothing. Shallow
  draft: the problem, what is known, and the questions to settle before building.
status: 'Todo'
phase: 1
depends_on: ['039']
purpose: 'Problem statement and open questions for task 081; not yet a build spec.'
---

# Task 081: Deploys without downtime

## TL;DR

- **Why**: each merge to `main` deploys, and each deploy has a few seconds of downtime
  ([ADR-023](../docs/adr/ADR-023-safe-delivery.md) NEG-004). On 2026-12-24 the owner got a 404 from the confirm link in
  a Kupro email. The API had restarted at about that time, so the deploy is the likely cause; it is not proven.
- **What**: a person or agent using Kupro during a deploy or an automatic rollback sees no error.
- **Status**: shallow on purpose. Settle the open questions with the owner first.

## What is known

- Dokploy runs the generated `deploy/docker-compose.yaml`, and Compose stops a container before it starts the new one.
- ADR-023 rejected blue/green for its memory use and custom Traefik routing on one VPS (ALT-002), "until downtime per
  deploy matters". This task reopens that, so its outcome changes ADR-023.
- Old and new code can already share one schema: migrations are expand/contract, and E2E's N-1 job tests it.

## Open questions

1. **Measure first**: how long is the gap, and for which of `web`, `api`, `site` and `keycloak`? Poll each address
   during a deploy.
2. **How**: start the new container before the old one stops (Swarm mode's `start-first`, or a rollout step for
   Compose), or two stacks behind Traefik? Does the VPS have the memory, and does Dokploy support it?
3. **Two API versions at once**: are background jobs, the outbox and SignalR connections safe for that overlap?
4. **Fallback**: is a "Kupro is updating" page that retries by itself enough, as a cheap first step or for Keycloak?

## Acceptance criteria (draft)

- Polling the app, the API and the site once a second through a normal deploy and a rollback gives no failed request.
- CD measures this on every deploy, so a regression shows.

## Not

- Postgres upgrades and host reboots.
- More than one VPS.
