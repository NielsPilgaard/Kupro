---
title: 'Task 054: Ask Kupro: answers to questions about Kupro, typed or spoken'
description: >-
  People can ask Kupro how Kupro works ("Hvordan importerer jeg et projekt?", "what does the delivery plan show?") and
  get a short answer in their language, as text or read aloud, with a link to the page where it is done. Answers come
  only from Kupro's own help content, which this task writes. Same operation in API, CLI and MCP. Draft: grill before
  building.
status: 'Todo'
phase: 2
depends_on: ['036', '048']
purpose: 'Implementation spec for task 054.'
---

# Task 054: Ask Kupro: answers to questions about Kupro, typed or spoken

## TL;DR

- **Why**: the owner's real voice misses include how-to questions ("Hvordan importerer jeg et projekt?"). Today
  [task 048](048-voice-understanding.md) D7 sends such a question to the page where it is done, which helps only when
  the person already knows what to do there. A short answer, then the page, is what they asked for.
- **What**:
  1. A help corpus: short, factual articles in Danish and English about what Kupro does and how, kept in the repo next
     to the code they describe.
  2. An `ask` operation: a question in, an answer out, with the articles it used and the pages it points to. It is
     grounded: when the help content doesn't cover the question, it says so and does not guess.
  3. Two ways in: voice (the reader hears a question and the voice card shows the answer, optionally read aloud) and
     typed (the command palette, `kupro ask`, an MCP tool).
  4. An eval: a question corpus with the facts and pages each answer must have, run like task 048's eval.
- **Not**: questions about the workspace's data ("how many issues are open in Sprint 50?"), changes of any kind, a
  chat that remembers earlier questions, or a support inbox. See Open questions.
- **Status**: draft. Settle the open questions (grill) and pick a prototype before any `web/` code.

## Context

- Voice already detects questions and never changes anything on one (task 048 D4). D7 maps a how-to question to a
  page. This task adds the answer and keeps the page as the link under it.
- Kupro has no user-facing help today: `site/` holds the landing, pricing and legal pages, and `docs/` is written for
  contributors. The help corpus is new work, and most of this task's effort.
- Model calls go through the existing AI route for voice commands, under the workspace's AI hours
  ([ADR-013](../docs/adr/ADR-013-seats-billing.md)) and the EU vendor policy ([ADR-006](../docs/adr/ADR-006-eu-vendor-policy.md)).
  A workspace's own key is used the same way as for voice ([ADR-022](../docs/adr/ADR-022-ai-providers-byok.md)).

## Scope

### 1. Help corpus (`docs/help/<area>.<lang>.md`, proposed)

- One article per task a person does: create and edit issues, sprints, the delivery plan, imports per source, voice
  commands, the meeting agent, AI settings and own keys, members and roles, time tracking, the CLI and MCP setup.
- Each article: a title, the questions it answers, a few short steps, the page it is done on (a route the web knows),
  and the CLI command when there is one. Terms from the EN/DA glossary in [branding.md](../docs/branding.md).
- Danish and English side by side, written for the person using Kupro, not for contributors.
- A check in CI that each article's page route exists, so a renamed page can't leave a dead link.

### 2. The `ask` operation

- Input: the question, the language, and the page on screen (a hint, not a requirement).
- Retrieval: the whole corpus may fit in the prompt with prompt caching (ADR-015 IMP-006); measure before adding a
  search index. If it doesn't fit, pick articles by word overlap first, as the offline voice reader does.
- Output: the answer (a few sentences at most, in the question's language), the articles used, and up to three pages
  to open. When nothing in the corpus answers it: a fixed "I don't know that one" with the nearest articles.
- Rules: answer only from the corpus; never invent a feature, a page or a price; never change anything.
- Without a model (none set up, budget spent, vendor down): return the best-matching articles and their pages, with no
  generated answer.
- Parity ([ADR-001](../docs/adr/ADR-001-agent-parity.md)): REST endpoint, `kupro ask "<question>"`, and an MCP tool
  (agents can ask how Kupro works before they act).

### 3. Voice and typed entry points

- Voice: when the reader hears a question that is not about a specific issue, the card shows the answer with
  "Open <page>" under it. Reading the answer aloud is a per-person setting.
- Read-aloud: the browser's own speech synthesis first (no vendor of ours, no cost). Only a voice with
  `localService` runs on the device; a browser's other voices may send the text to its vendor, so pick a local
  voice and decide in grilling what happens when there is none (no read-aloud, or a remote voice the person
  agrees to). A server voice is a new vendor and needs an ADR-006 row: out of scope unless the browser voice is not
  good enough in Danish.
- Typed: an "Ask Kupro" entry in the command palette.
- UI rule 11: clickable prototypes in `prototypes/ask-kupro/` (answer in the voice card, in the palette, with and
  without read-aloud), and the owner's pick recorded here before `web/` code.

### 4. Eval

- A question corpus (`tests/Kupro.Tests/Ask/corpus/*.jsonl`), at least 150 questions, at least half Danish: how-to
  questions, phrasing variants, Whisper errors, and questions the corpus can't answer (the answer must say so).
- Each case lists the facts the answer must contain and the page it must link. Scored offline for retrieval (right
  articles and pages) and with a model run for the answer, reported per language with cost and latency.

## Open questions

- Questions about the workspace's own data ("what is Anna working on?", "is KUP-12 late?"): same entry point, or a
  separate task? They need permission checks per issue and a different kind of grounding.
- Where the help corpus lives: `docs/help/` in this repo, or pages on the public site that the app also reads? Public
  pages would help search and new visitors, but must not show anything a logged-out visitor shouldn't see.
- Do questions count against the workspace's AI hours like voice commands, or are they free up to a limit, since they
  save support time?
- Should an unanswered question be kept (opt-in, without personal data) to show which articles are missing? Same
  privacy question as task 048's case capture.
- Is the browser's Danish voice good enough on Windows, macOS, iOS and Android? Test before deciding on read-aloud.

## Testing

- Unit tests for retrieval and the "no answer" path.
- Integration tests for the endpoint, the CLI command and the MCP tool, with a fake model.
- The eval in §4: retrieval in CI with hard thresholds; the model run on each prompt change, its report committed
  with that PR.
- Playwright: ask by voice (text path) and from the palette; the answer and its page link appear.
