---
title: 'Task 052: Fallback AI providers'
description: >-
  Kupro's AI features run on one vendor, Scaleway, so an outage there leaves only keyword matching. This task adds an
  ordered list of providers per capability, so a call that fails on the first provider is retried on the next (Corti,
  TensorX, or a model we run on Hetzner GPUs). A workspace's own key still never falls back to Kupro's key. Draft:
  grill and settle the ADR changes before building.
status: 'Todo'
phase: 2
depends_on: ['035', '048']
purpose: 'Implementation spec for task 052.'
---

# Task 052: Fallback AI providers

## TL;DR

- **Why**: transcription, meeting proposals and voice commands all go to Scaleway. When Scaleway is down or slow, the
  microphone and the semantic reader stop and people get keyword matching. Voice is the core product (task 048), so one
  vendor is one point of failure.
- **What**: a route resolves to an ordered chain of providers instead of a single one. A call that times out, gets a 5xx
  or 429, or can't connect moves to the next provider in the chain. A circuit breaker skips a provider that keeps
  failing, so we don't pay its timeout on every call.
- **Who it covers**: Kupro's server routes first. A workspace can chain its own connections, but the chain never
  reaches Kupro's key ([ADR-022](../docs/adr/ADR-022-ai-providers-byok.md) decision 7 stands).
- **Candidates**: Corti (DK), TensorX, and open models (Whisper, an open LLM) that we run ourselves on Hetzner GPUs (DE).
  Each one needs a row in the [ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md) register before it carries traffic.
- **Not**: picking providers by price, splitting load between providers in normal operation, or changing the models
  Scaleway serves.
- **Status**: draft. Settle the open questions (grill) and the ADR changes before any code.

## Context

- Today: [ADR-015](../docs/adr/ADR-015-meeting-agent-vendors.md) decision 4 sets server routes (`MeetingAgent:*`).
  ADR-022 adds workspace routes in front of them. `IAiRouter.Resolve` returns one route.
- When a call fails, only that call falls back to keyword matching (ADR-015 IMP-007, ADR-022 decision 7). The status
  doesn't change and no other provider is tried.
- The 2026-12-09 eval run in task 048 hit the 10 s client timeout on over 60 calls. The cause was model reasoning, not
  an outage (p95 is 1.3 s with reasoning off). Still, a real outage would look the same to a user.

## Scope

1. **ADR changes** (before code):
   - ADR-015: server routes become ordered chains per capability and language, and the ADR records which fallback
     providers and models were picked and why.
   - ADR-022: routes get an order, `IAiRouter` returns a chain, and decision 7 says what a workspace chain may do (only
     its own connections, never Kupro's key).
   - ADR-006: a register row for each new vendor (Candidate until checked, Chosen when it carries traffic), including
     where data is processed and stored and whether it is used for training.
   - [ADR-010](../docs/adr/ADR-010-performance-budget.md): how fallback fits the voice latency budget (see open
     questions).
2. **Provider types**: a registry entry per vendor ([ADR-022](../docs/adr/ADR-022-ai-providers-byok.md) decision 1). A
   self-hosted model on Hetzner needs no new type if it speaks the OpenAI API (vLLM, a Whisper server). Write an adapter
   only for an API that doesn't.
3. **Router and resilience**:
   - `IAiRouter.Resolve` returns an ordered list of routes. The seams (`ISpeechToText`, `IProposalExtractor`, the voice
     interpreter) try each in turn.
   - What fails over: timeout, 5xx, 429 and connection errors. A 400 (our request is wrong) does not; it would fail on
     every provider.
   - On a server route, 401 or 403 means our own key is broken: fail over and alert. On a workspace connection it marks
     the connection `rejected`, as now.
   - A circuit breaker per provider, built on the resilience pipeline already in `Kupro.ServiceDefaults`.
   - Keyword matching stays as the last step when every provider has failed.
4. **Correctness across providers**:
   - Each proposal and voice reading already records its model (ADR-022 decision 8). Add the provider, so approval
     stats and eval results can be split by provider.
   - Transcription per utterance may switch provider in the middle of a meeting. Check the hint prompt and the
     language code on each provider.
5. **Evaluation**: run `VoiceModelEvalTests` (task 048) and the extractor spike set (ADR-015 IMP-006) against each
   fallback model, and commit the reports. A fallback must reach the thresholds in task 048 §2, or the ADR records how
   far below them it is and that we accept that.
6. **Observability** ([ADR-014](../docs/adr/ADR-014-observability.md)): metrics for calls per provider, failovers, open
   circuits and latency per provider. An alert when traffic has been on a fallback for longer than N minutes. A panel
   on the AI dashboard in `infrastructure/observability/`.
7. **Cost**: list prices in each provider type. If a fallback costs more per hour, run the `pricing` skill so
   [ADR-013](../docs/adr/ADR-013-seats-billing.md) still holds when everything runs on the fallback.
8. **Parity** ([ADR-001](../docs/adr/ADR-001-agent-parity.md)): server chains are configuration only. For workspace
   chains, route order goes through REST and CLI (`kupro ai routes …`), and MCP can read it, as ADR-022 decision 9 says.
   The Settings page shows the order. Reordering in a list is a small change to an existing screen, so it needs no
   prototype unless the design changes.
9. **Deploy**: new production parameters (keys, endpoints) go in the AppHost and in
   [docs/runbooks/deploy.md](../docs/runbooks/deploy.md). Accounts, contracts and GPU servers go in
   [manual-steps.md](manual-steps.md).

## Acceptance

- [ ] ADR-015, ADR-022, ADR-006 and ADR-010 are updated and accepted by the owner.
- [ ] With Scaleway blocked (fault injection in a test), transcription, proposals and voice commands are served by the
      fallback, and the result records the provider.
- [ ] A workspace route whose connections all fail degrades to keyword matching and never calls Kupro's key.
- [ ] A 400 from the first provider does not fail over.
- [ ] After repeated failures the circuit opens and the primary is skipped until it recovers. Covered by an integration
      test with a fake provider.
- [ ] Voice commands stay within the latency budget when the primary is down and its circuit is open.
- [ ] An eval report per fallback model is committed.
- [ ] Metrics, the alert and the dashboard panel exist and pass the Grafana drift check.

## Open questions (to grill)

- **Which vendors, for which capability?** Corti is Danish and strong on clinical speech. Does it offer general
  transcription and chat with a JSON schema, outside healthcare, under terms we can accept? TensorX: check who runs
  it, where it hosts and processes data, its contract terms and its model list before adding it to ADR-006. Hetzner:
  which GPU (and whether one server is enough), which models (Whisper large-v3 or Hviske for Danish, an open LLM for
  proposals), and who keeps it patched and on call.
- **Self-hosted vs. a second API vendor**: a Hetzner GPU is a fixed monthly cost and our own operations work, but it
  brings no new processor. A vendor is pay per use, with no operations work, but it is a new subprocessor in the DPA.
  Do one of each, or only one?
- **Latency**: voice commands have a tight budget. Fail over after a short primary timeout (for example 3 s), or
  hedge (send to the fallback too when the primary is slow)? Hedging doubles cost on slow calls.
- **Meetings**: should a meeting that has failed over stay on the fallback until it ends, so proposals don't switch
  models halfway through?
- **Workspace chains**: does anyone need them now, or do server chains alone cover the outage case? Leaning: server
  chains first, workspace order later.
- **Privacy**: is a fallback subprocessor something every workspace accepts up front in the DPA, or can a workspace
  opt out (and get keyword matching during an outage instead)? This is a legal question for the owner.
- **Self-hosters**: they configure chains in `MeetingAgent:*`. Is the config format worth changing for them, or does
  a list under each route cover it?
