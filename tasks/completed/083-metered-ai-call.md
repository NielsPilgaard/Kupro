---
title: 'Task 083: One module for a metered AI call'
description: >-
  Five places repeat the same steps around an AI call: route, rejected key, budget, usage, fallback. One module owns
  them, and an AI answer that isn't valid JSON falls back instead of losing what was said.
status: 'Done'
phase: 2
depends_on: ['017', '035']
purpose: 'Implementation spec for task 083.'
---

# Task 083: One module for a metered AI call

## TL;DR

- **Why**: an AI vendor that answers `200` with something other than the expected JSON throws past every catch. In a
  meeting the model is asked before the sentence is saved, so the sentence is lost, which
  [ADR-015](../../docs/adr/ADR-015-meeting-agent-vendors.md) IMP-007 rules out. Workspaces can connect their own endpoints
  ([035](../035-ai-connections.md)), which makes odd answers more likely.
- **What**: one module runs a vendor call and answers with the value or a named outcome. Each feature keeps its own
  fallback and wording.
- **Where**: `Features/Meetings/MeetingService.cs` (`AddAudioAsync`, `ExtractAsync`), `Features/Voice/VoiceService.cs`
  (`TranscribeAsync`, `TidyAsync`, the model reading), `MeetingAgent.cs`, `VoiceInterpreter.cs`.
- **Not**: fallback vendors ([052](../052-ai-fallback.md), which gets one place to plug into), new models, prompts, prices.

Found by reading the code in the architecture review on 2026-12-26. Write the failing tests first.

## Scope

- **Input**: the capability, the language, the feature that pays, and the call to make.
- **Outcomes**: a value, no model configured, the workspace's key is rejected, the month's hours are spent, today's
  server-wide ceiling is reached, or the vendor failed.
- **Inside**: the route; never using Kupro's key when the workspace's own is rejected
  ([ADR-022](../../docs/adr/ADR-022-ai-providers-byok.md)); the budget check
  ([ADR-013](../../docs/adr/ADR-013-seats-billing.md)); recording usage; rejecting the connection on 401 and 403; and
  deciding what counts as "the vendor failed".
- **Malformed answers count as failed**: a body that isn't JSON, and a field of the wrong type (a confidence sent as
  text). One bad action in a list is skipped and the others are kept.
- **The feature is always given.** Today it defaults to Meetings, so a forgotten argument books voice usage as meetings.
- **The ceiling gets its own text**: "try again tomorrow". Today the microphone says the hours are used up for the
  month. Keep the error codes, or change them together in the web, the CLI and `MeetingBudgetTests`.
- The chat-completion request and the reading of actions, copied in `MeetingAgent` and `VoiceInterpreter`, become one.
- Voice keeps its 3-second limit: it gives up on time and uses the offline reading.

## Acceptance criteria

- [x] A meeting sentence is saved, with keyword proposals, when the model answers with HTML, broken JSON or wrong types.
- [x] A voice command gets the offline reading in the same cases, never a `500`.
- [x] A rejected own key never leads to a call with Kupro's key, in any of the five places.
- [x] At the daily ceiling the person is told it works again tomorrow, in English and Danish.
- [x] The route, budget and usage steps are written once.

## Choices made

- The module is `AiCalls` in `Features/Ai/`; `AiChat` next to it makes the chat request and reads the actions.
- **Anything the vendor call throws counts as failed**, except the person leaving. The upload is read before the call, so
  one that is too large stays the sender's error.
- **An answer that can't be read is still metered** when it shows that a model ran, since the vendor bills it. An HTML page
  or an error body costs nothing.
- **An answer cut off at the token limit** now falls back to keyword matching; before, a meeting got no proposals.
- **A seventh outcome, `TimedOut`**, is voice's 3-second limit, so its metric still tells a slow model from a failing one.
- **The daily ceiling has a new code**, `ai_daily_limit`, the same in meetings and voice. The month's codes are unchanged.
  `dailyLimit` sits next to `budgetSpent` and `spent`, which stay true, so older clients keep working.
- **Out of hours wins over the ceiling**: a workspace that has used its month isn't told "tomorrow". Its refusals count as
  `budget`, not `ceiling`, in the metrics.
- The voice metric says `refused` for every command on a rejected key; before, only the first, then `no_model`.

## Testing

- The module with a fake vendor: a table of vendor behaviour (fine, 401, 403, 500, timeout, not JSON, wrong types)
  and budget state, with the expected outcome, recorded usage and connection status.
- One integration test per feature that its fallback is used. Repeated cases in `MeetingBudgetTests`,
  `AiConnectionTests` and `VoiceTests` that the table now covers go.
