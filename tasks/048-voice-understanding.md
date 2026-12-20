---
title: 'Task 048: Voice understanding — semantic reading, measured on a Danish and English corpus'
description: >-
  Voice control is the core product, and today it misses clear commands ("Markér KCM-1 som færdig"). This task makes
  understanding measurable and good: a large Danish and English corpus of utterances with the expected reading, an
  eval that runs it against the real models and the offline reader, a semantic offline reader instead of fixed regexes,
  and a model path with better context and examples. Tuned with real AI calls, not only fakes.
status: 'In progress'
phase: 2
depends_on: ['036']
purpose: 'Implementation spec for task 048.'
---

# Task 048: Voice understanding — semantic reading, measured on a Danish and English corpus

## TL;DR

- **Why**: one push-to-talk command that does nothing costs more trust than any other bug. The owner's first real try
  ("Markér KCM-1 som færdig.") came back "not understood". Voice is the core product, so its understanding is
  measured, not guessed.
- **What**:
  1. A corpus of at least 500 utterances, at least half Danish, each with the reading it must give.
  2. An eval that runs the corpus against the real model (with a key, reported per category, language, cost and
     latency) and against the offline reader (in CI, with hard thresholds).
  3. A semantic offline reader: intent and slots from lexicons, any word order, fillers and Whisper errors tolerated.
  4. A model path with richer context, few-shot examples and transcription hints.
- **Where**: `Features/Voice/`, `tests/Kupro.Tests/Voice/` (corpus, eval, reader tests).
- **Not**: new operations beyond D7 to D9 (those are [task 056](056-voice-parity.md)), a new UI, storing audio or utterances, changing the meeting agent's extractor (see D3).

## Triage (2026-12-08)

"Markér KCM-1 som færdig." → `none / notUnderstood`. Two causes, both possible on that call:

- **Offline reader**: no rule for "markér/mark … som/as …"; it knew only "flyt/sæt … til …" and "… er færdig". The
  model path falls back to it on any vendor failure, and it was the only reader when the model returned nothing.
- **Model**: the prompt said "never invent keys", while the issue list it sees holds only up to 60 active issues of the
  project on screen. A key that was said but isn't in that list (KCM-1, a Jira-imported epic) was likely dropped.

First fix, same day (on the working branch, not yet merged): "markér/mark/sæt/set X som/as <state>" and "sæt X i
gang" rules; the offline reader now also runs when the model reads nothing (a floor, not only a fallback); the prompt
tells the model to use a said key even when it isn't listed. Tests cover these. This task replaces the stopgap with
the work below.

## Progress

Now (2026-12-14): 723 cases, 372 Danish; offline 100 % of the 714 `clear` cases and of the negatives. The figures in the
next two paragraphs are those of 2026-12-10, when this was first built.

Built: the corpus (then 587 cases, 303 Danish, in `tests/Kupro.Tests/Voice/corpus/*.jsonl`, fixture as in `recordings.md`),
the eval (`VoiceEvalTests` offline in CI, `VoiceModelEvalTests` with `KUPRO_VOICE_EVAL_*`), the semantic offline reader
(`VoiceReader`, D4 to D6 included), reader table tests (`VoiceReaderTests`), and §4's said-key lookup, prompt (rules,
neutral few-shot examples) and reconcile. Offline: 100 % of the then 557 `clear` cases, 100 % of negatives with no change;
the passing ids are pinned in `corpus/offline-passing.txt` (rewrite with `KUPRO_VOICE_EVAL_PIN=1`). Model runs are in
`artifacts/voice-eval/`. First run (deepseek-v4.1-flash, no reasoning setting): 99.3 % of `clear` cases, 94.7 % overall
(offline 94.9 %), 3 of 7 `model` cases, all negatives; p50 4.4 s, p95 17.7 s, about 960 output tokens a command
(€2.93 per 1,000). Six calls failed and fell back to the offline reader. The thinking was the cost: with reasoning
off (2026-12-10, 72-case sample, `scripts/voice-eval.ps1`) the model is at p50 0.5 s, p95 1.3 s, €1.31 per 1,000.

Voice now never asks the model to think (`Voice:ReasoningEffort`, default `none`) and `Voice:Reader` picks the reader:
`OfflineFirst` (default), `Model` or `Offline`. OfflineFirst is the product's mode: the offline reader answers, and the
model is asked only when it read nothing or is unsure (words it couldn't place, a title matched only in part, a project
named that isn't one here). Edge cases go to the model; the offline reader closes the gap over time (below). On the
72-case sample (2026-12-10): Offline 87.5 %, Model 95.8 % (€1.31 per 1,000), OfflineFirst 97.2 % with the model asked
for 15 to 16 of 72 (€0.34 per 1,000), all 100 % on `clear` cases except Model. Latency follows Scaleway: the same
day a bare "say ok" took 4 to 9 s, so the OfflineFirst run's p95 was 16 to 28 s while clear commands answered in 10 ms.

### Closing the gap

The loop that makes the offline reader take over what the model does today:

1. **Measure in production (built).** `kupro.voice.reads{reader, why}` counts which reader was used and why: `clear`,
   `unsure`, `not_understood`, `no_model`, `budget`, `refused`, `timeout`, `failed`. Counts only, never the words. The share with
   `why` in `unsure` or `not_understood` is the gap. The Usage dashboard's "Voice understanding" row shows it
   (1 − `clear` / all, so fallbacks count as gap too) with reads per hour by reader and why.
2. **Collect cases (being built).** Without the words said, production can only say how big the gap is. With
   [task 059](completed/059-voice-reports.md) a person can send Kupro one failed command, the recording or the typed text, with a
   yes each time. Both are deleted within 30 days. It stays off until the owner's legal review.
3. **Turn cases into corpus lines (job).** A scheduled GitHub Action, weekly, takes only reports that an operator has
   closed after removing names and anything personal (task 059), never raw captured text, uses the
   model's reading as the proposed expectation, tags them `model`, and opens a PR on the corpus. A person checks each
   expectation before merge: the model is right most of the time, not always.
4. **Improve the reader (job).** After the corpus PR merges, an agent run (the same Action, or by hand with
   `/implement-task`) changes `VoiceReader` until those cases pass, with the gates already in CI: no pinned case
   regresses, all negatives stay unchanged. It moves passing cases from `model` to `clear` and re-pins.
5. **Check (built).** `pwsh scripts/voice-eval.ps1` compares the readers on a sample, about €0.05 to €0.15 a run.

Step 4 must not send captured text to a vendor outside the EU (ADR-006): run it on the reviewed corpus lines only,
after a person has removed names and anything personal, or on an EU-hosted model.

Cases tagged `model` need meaning the offline reader can't have ("the customer portal" is Kundeportal).

Built 2026-12-10: `Voice:ModelTimeout` (3 s; the AI client's own cap is one 5 s attempt since #93): a command the
model hasn't answered by then uses the offline reading, counted as `why="timeout"`. Dictation's tidy keeps the client's
5 s. The gap panel is on the Usage dashboard.

Built 2026-12-13: D8, renaming, in [task 057](completed/057-rename-by-voice.md).

Built 2026-12-14: D7, every page (corpus now 723 cases). Choices made, to check:

- A page opens only when every word is accounted for, so "Åbn oversæt indstillinger til dansk" is still that issue, and
  "vi har nye medlemmer" is chat. So is a remark made of small words only ("medlemmerne er her").
- An issue titled exactly what was said wins over the page: with an issue "Indstillinger", "åbn indstillinger" opens the
  issue; "åbn indstillingerne" and "indstillinger" still open the page.
- "How do I import?" is the wizard; "how do I find (or see, open) the imports?" is the list.
- "Settings" opens Members for a Member, as the app's Settings link does. Imports and team time answer `ownersOnly` to a
  Member; the time pages answer `timeOff` while time registration is off.
- The prompt also says that another person's issues are a list, not `myIssues`: with reasoning off the model had been
  wrong on 6 of the 9 `person` cases (5 with the page views added); now
  [9 of 9](../artifacts/voice-eval/2026-12-14-deepseek-v4.1-flash-none-Model-9.md). Runs of 2026-12-14, before the last 8
  cases were added: [Model 99.1 %](../artifacts/voice-eval/2026-12-14-deepseek-v4.1-flash-none-Model-109.md) and
  [OfflineFirst 99.1 %](../artifacts/voice-eval/2026-12-14-deepseek-v4.1-flash-none-OfflineFirst-109.md) on the 109-case
  sample (€0.33 per 1,000), [55 of 55 page cases](../artifacts/voice-eval/2026-12-14-deepseek-v4.1-flash-none-Model-55.md),
  all negatives unchanged.

Built 2026-12-16: D9, a new sprint (corpus now 755 cases; the `pending` cases are `clear` now). `DELETE /sprints/{id}`,
`kupro sprint delete` and `manage_sprint` action `delete` take only a planned sprint with no issues; the card's Undo
uses it. The sprints page has no delete button (not asked). Choices made, to check:

- The name follows the latest numbered sprint ("Sprint 7" → "Sprint 8", "Q1 2" → "Q1 3"), else "Sprint {count + 1}".
  The length is the latest sprint's (14 days when there is none).
- With no date said, the sprint starts the day after the last one ends, moved past a weekend; if that is past, next
  Monday. A said year or month is its first Monday; a day and month already past is next year's.
- The card shows the name and dates, with the year when it isn't this one ("Sprint 3 4 Jan – 17 Jan 2027").
- The offline reader understands ISO dates, day and month ("1. marts", "March 1st"), a month, a year or "næste år/next
  year", a weekday, "next week", today and tomorrow. Anything else left over makes it unsure, so the model is asked.
- A cue without a verb ("nyt sprint for 2027") must open the sentence: "det nye sprint starter på mandag" is a remark,
  and so is any negation. Another project can be named ("new sprint for the mobile app"); else the one on screen.
- The model answers `createSprint` with the value "2027", "2027-03" or an ISO date. Runs of 2026-12-15 on the final
  prompt: [Model 34 of 34](../artifacts/voice-eval/2026-12-15-deepseek-v4.1-flash-none-Model-34.md) and
  [OfflineFirst 34 of 34](../artifacts/voice-eval/2026-12-15-deepseek-v4.1-flash-none-OfflineFirst-34.md) new-sprint
  cases; on the 132-case sample (an earlier prompt) OfflineFirst 132 of 132, Model 95.5 % (failures that were there
  before, plus one since fixed), all negatives unchanged.

Built 2026-12-18: §5. A `notUnderstood` reading carries `suggestion` and `examples` (API, `kupro say`, the card).
Choices made, to check:

- The suggestion and examples are commands in the language spoken, made by the server and read back through the
  offline reader before they are sent: each one is kept only when it reads as meant, with no word left over. So a tap on
  "Mente du …?" works offline, and a key in an example is one from the workspace.
- A near-miss is a change heard without its issue ("markér den som fædig" on KCM-1), or an issue or page said with a
  word one letter off (two from 8 letters, same first letter): a state word ("fædig") or a page name ("indstilinger").
  The issue is the key said, else the title the other words name in full, else the one on screen; a key said that
  isn't in the workspace makes no suggestion, nor does a state the issue already has. A word the reader knows
  ("medlemmer") is never a misspelling of another ("medlemmerne").
- Examples follow what was tried: a change gets that change on the key said, else the issue on screen, else the first
  active issue; a navigation word gets "åbn indstillinger" and "vis mine opgaver"; anything else gets "markér … som
  færdig" (or "genåbn" for a done issue) and "åbn …". A question or a negation (D4) gets no suggestion and only examples
  that change nothing. No issues at all: pages only.
- The suggestion is a button that reads the command; the examples are text only, since one could change an issue nobody
  picked. Close keeps focus, so Enter never runs a suggestion. `notFound` and the other reasons get neither. A reading
  that comes back after a switch to another workspace keeps its card (for its report) but loses both, since they
  name the old workspace's issues.
- The corpus has no near-miss cases yet: `VoiceNearMissTests` holds them, and checks that no corpus negative is offered
  a command and that every command offered for a corpus case reads as something.

Model comparison (2026-12-18), model reader only, 259-case sample, reports in `artifacts/voice-eval/2026-12-18-*`:

| Model, reasoning | All | da | en | Negatives | p50 | p95 | Out tokens/cmd | €/1,000 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| deepseek-v4.1-flash, none (default) | 97.7 % | 97.7 % | 97.7 % | 97.7 % | 2271 ms | 3023 ms | 32 | 0.96 |
| deepseek-v4.1-flash, low | 96.5 % | 100 % | 93.1 % | 100 % | 3018 ms | 3027 ms | 10 | 0.15 |
| glm-5.3, none | 94.2 % | 93.0 % | 95.4 % | 97.7 % | 760 ms | 3021 ms | 47 | – |
| qwen3.8-27b, none | 98.5 % | 99.2 % | 97.7 % | 100 % | 1132 ms | 3024 ms | 71 | 1.55 |

- Every p95 is the 3 s timeout: the slowest calls fall back to the offline reading. With reasoning low most calls time
  out (the model's reading was used for 17 of 259), so its score is mostly the offline reader's.
- glm-5.3 misreads page requests ("Nyt projekt", "import a project from Jira") as a new sprint.
- qwen3.8-27b's € is at €0.60/M in and €3.30/M out (owner, 2026-12-18), without cached input; the report has tokens
  only, since `scripts/voice-eval.ps1` takes rates with `-EuroIn`/`-EuroOut` and the run had none.
- mistral-small-3.2 was started and stopped; the owner skipped it.
- **Owner's decision (2026-12-18)**: the default stays deepseek-v4.1-flash with reasoning none. No ADR-015 change.

Next: the transcription hint once the recordings exist.

## Decisions

- **D1 (owner, 2026-12-08)**: voice understanding is core product. Many tests, Danish and English equally, and real
  model runs are part of the work, not an afterthought.
- **D2 (proposed)**: the corpus is the spec. A reading the corpus doesn't cover is not promised; a bug report becomes
  a corpus case before it becomes a fix.
- **D3 (proposed)**: the meeting agent's `KeywordProposalExtractor` keeps its strict rules. Meeting transcripts are
  long and loose matching there proposes noise; a voice utterance is one short command the person confirms. The voice
  reader gets its own semantic matcher and may reuse the meeting value helpers (`ProposalValues`).
- **D4 (proposed)**: a question or a negation never changes anything: "er KUP-1 færdig?", "KUP-1 er ikke færdig",
  "don't close KUP-3" read as `none` (or navigate to the issue for a question). False changes cost more than misses.
- **D5 (owner, 2026-12-08)**: "klar" means ready for review, not done ("KUP-3 er klar" → in review).
- **D6 (owner, 2026-12-08)**: "ud af sprintet/out of the sprint" takes the issue out of its sprint and sets it to
  backlog. The sprint operation needs a "no sprint" value for this (API, CLI and MCP parity, ADR-001).
- **D7 (owner, 2026-12-08)**: navigation reaches every page, not only issues, lists, boards, sprints and the plan.
  Two real misses: "Naviger til AI-indstillinger" must open `/settings/ai`, and "Navigér til Importerer projekt"
  (Whisper's "importér projekt") must open `/imports/new`. `VoiceView` gains settings, AI settings, imports, new
  import, members, new project, time and team time.
  A how-to question goes to the page where it is done (owner's miss: "Hvordan importerer jeg et projekt?" →
  `/imports/new`); per D4 it still changes nothing.
- **D8 (owner, 2026-12-08)**: renaming an issue is a voice operation. Built in [task 057](completed/057-rename-by-voice.md), for meetings too. Real miss: 'Ændre titlen på "Fiks det
  ordentligt" til "Fiks det ordentligt 2 - Electric Boogaloo"'. A new `title` operation (the issue update already
  has the field in API, CLI and MCP), with the issue found by its old title and the new title kept word for word.
  Accept the common "ændre" for the imperative "ændr".
- **D9 (owner, 2026-12-08)**: creating a sprint is a voice operation. Real miss: "Lad os lave et nyt sprint for 2027."
  A new `createSprint` operation for the project on screen: dates from what was said (a year means its first Monday,
  2027-01-04), the project's usual sprint length when none is said, the next name in the series. Like a new issue it
  always waits for a tap. Needs the operation in API, CLI and MCP if the sprint create lacks any of it (ADR-001).
  Undo (owner, 2026-12-14): a sprint can't be deleted today, so D9 adds a delete to the API, CLI and MCP that only takes
  a planned sprint with no issues in it, and the card's Undo uses it.
- **D10 (owner, 2026-12-10)**: a new issue said without a title opens the new-issue form. Real miss: "Ny opgave".
  `VoiceView` gains `newIssue`, with the project that was said preselected ("opret en opgave i kundeportalen"); the
  web opens the dialog over the current view, and the CLI points at `kupro issue create`. Built.
- **D11 (owner, 2026-12-10)**: questions about Kupro itself ("hvordan importerer jeg et projekt?") get an answer, not
  only a page. Out of scope here: [task 054](054-ask-kupro.md).

## Scope

### 1. Corpus (`tests/Kupro.Tests/Voice/corpus/`)

One JSONL file per area, one case per line:

```json
{"id":"da-state-017","lang":"da","said":"markér KCM-1 som færdig","screen":{"project":"KUP","issue":null},
 "expect":{"kind":"operations","ops":[{"op":"state","issue":"KCM-1","value":"done"}]},"tags":["state","imperative"]}
```

- **Fixture workspace**: one seeded workspace the whole corpus reads against: projects KUP (Kupro) and KCM
  (imported), ~40 issues with realistic Danish and English titles, members with Danish names (Søren, Ærtebjerg,
  Anne-Marie, two people named Anna), open and next sprints with names.
- **Size and spread**: ≥ 500 cases, ≥ 250 Danish, ≥ 30 per operation per language, ≥ 60 navigation, ≥ 80 negatives.
- **Phrasing families**, each in both languages:
  - imperative ("luk KUP-3"), declarative ("KUP-3 er færdig"), first person ("jeg er færdig med KUP-3", "I'm done
    with KUP-3"), polite and filler ("kan du lige …", "please …", "øh …"), word order variants ("som færdig, KUP-3");
  - synonyms per state: done (færdig, lukket, afsluttet, løst, resolved, finished, shipped), in progress (i gang,
    arbejder på, går i gang med, started), in review (klar, til review, til gennemgang, ready for review), todo, backlog,
    canceled (annuller, drop, aflys), reopen (genåbn → todo);
  - Danglish ("sæt KUP-12 til done", "flyt til in progress");
  - references: key, "den her/this one" with an issue on screen, by title ("login-fejlen", "the Safari bug"), with
    Danish definite suffixes, ambiguous titles that must give candidates;
  - people: first name, full name, misspelled or mis-heard, "mig/me", "ingen/nobody", two people with the same name;
  - sprints: next/current/this/named, "ud af sprintet/out of the sprint" → no sprint and backlog (D6);
  - estimates: digits and number words ("tre timer", "en halv dag", "two days"), units;
  - comments and new issues with the text kept in the utterance's language;
  - two changes in one breath ("flyt KUP-1 til næste sprint og giv den til Anna"), with the pronoun carried over;
  - Whisper output: spoken keys ("kup tolv", "K U P 12", "kup-12"), missing hyphens, wrong case, stray punctuation,
    common mis-hearings of Danish words;
  - negatives: chat, questions, negations (D4), commands for things Kupro can't do, keys in other workspaces.
- **Sources**: written by the agent, plus real speech: the owner records ~60 short commands (manual step), which are
  transcribed once and kept as text only. No audio enters the repo.

### 2. Eval (`VoiceEvalTests`, `scripts/voice-eval.ps1`)

- Seeds the fixture workspace (Testcontainers), runs every case through `VoiceService` (text path), and compares the
  reading: kind, per operation `op`, issue or candidates, value; navigation target; `none` reason.
- **Offline mode (CI)**: the offline reader only. Hard thresholds: ≥ 90 % exact on cases tagged `clear`, 100 % on
  negatives (no change ever proposed), and no case that passed before may fail (a pinned list of passing ids).
- **Model mode** (`KUPRO_VOICE_EVAL_ENDPOINT`, `_KEY`, `_MODEL`; skipped without them): real calls through the same
  `OpenAiVoiceInterpreter`. Reports to `artifacts/voice-eval/<date>-<model>.md`: accuracy per tag and language, the
  failing cases with what came back, p50/p95 latency, tokens, and € per 1,000 commands at ADR-013 rates. Targets:
  ≥ 97 % exact overall, ≥ 95 % in each language, 100 % on negatives, p95 under the 3 s budget of task 036.
- **Model comparison**: the same run for the default model and at least two other Scaleway chat models, and with
  reasoning effort low vs none. The result goes in the report; changing the default is an ADR-015 change done with
  the pricing skill, not silently here. Done 2026-12-18 (see Progress): the default stays.
- **Decision-model tier (to explore, 2026-12-10)**: a decision model answers a typed question with fixed options in one
  pass and returns a probability for each option, at ~$0.02–0.05 per million input tokens (cents per 1,000
  decisions). It cannot write free text. Fit: offline → decision → chat model. Ask it only when the reader is unsure;
  the options are the kind, the candidate issues or pages, and the state, person or sprint, each with a "none" option.
  The top two probabilities give §5 near-misses and could replace the hand-coded `Unsure`. New-issue titles and
  low-confidence cases still go to the chat model. Risks: most decision models seldom pick "none" when nothing
  applies (18–27 % in arXiv 2611.22949; Gemini-Decision-1 87 %), and 1–11 % of answers change when the options are
  reordered, so the negatives must stay at 100 %. **On hold (owner, 2026-12-10)**: no new vendor; wait until
  Scaleway, Hetzner or OVHcloud offers decision models, then run a sample eval.
- **Audio mode** (optional, with the recordings): WAV → Whisper → reader, to measure what transcription costs in
  accuracy and to tune the transcription hint (§4).
- Cost of one model run: ~500 calls × ~2,000 input tokens ≈ 1 M tokens ≈ €0.60 at today's rates; cheap enough to run
  on every prompt change.

### 3. Semantic offline reader (`Features/Voice/`)

Replaces `KeywordVoiceInterpreter`'s regexes for operations; still offline, deterministic and fast (< 5 ms).

- **Normalize**: case, punctuation, spoken keys (`NormalizeKeys`), number words → digits, Danish and English fillers
  removed, diacritics folded for matching only. Since 2026-12-16 also keys Whisper heard as a sound-alike with digits
  ("kub 12", "cup 33", "Q12" but not Q1 to Q4; b/p, c/g/k and o/u fold together; only when one project key matches,
  never before a unit as in "kop 3 timer") and "opgave 12", "sagen nummer tre", "task 12", "issue 12" for the project
  on screen, or the only one. On the 71 recording lines read by synthetic voices (see the transcription hint below),
  whisper-large-v3: 30/39 keys after normalizing (31/39 with the hint), against 5/39 before (14/39 with the hint), so
  the hint adds little for keys once this is in.
- **Clauses**: split on "og/and/, og så/then" where each side holds an intent; a pronoun in a later clause means the
  earlier clause's issue.
- **Intent and slots**: per language, lexicons of verbs, state words, sprint words, assignment and estimate cues; an
  operation is chosen by score from the cues present, in any order, and its slots are filled from what is left.
- **References**: keys first; "den her/this" → issue on screen; otherwise the remaining content words matched against
  issue titles (token overlap, Danish definite suffixes stripped) → one issue or candidates.
- **People**: fuzzy match on first and full names (edit distance), ties → no assignee rather than a guess.
- **Questions and negations** (D4): detected before any operation is proposed.
- **Confidence**: from slot completeness and match quality, so the existing `held` rules still decide what waits.
- The navigation patterns move to the same lexicon approach.

### 4. Model path

- **Context**: issues whose keys were said are looked up (any project in the workspace) and added to the hints with
  title and state; with no project on screen, hints come from all projects.
- **Prompt**: few-shot examples in Danish and English (from the corpus, kept out of the eval's scored set), the
  question/negation rule (D4), and the stable-prefix order for the prompt cache (ADR-015 IMP-006).
- **Reconcile**: the model wins; the offline reader is the floor when the model reads nothing. When both read a change
  and they disagree on the issue, the operation is held as low confidence.
- **Transcription hint**: project keys and member names passed to Whisper as its `prompt`, if Scaleway's endpoint
  accepts it, so "KCM" and Danish names are heard right. Measured in audio mode before it ships. 2026-12-15: Scaleway
  accepts `prompt` and the hint words don't leak into the text; on 40 FLEURS clips with no keys or names it changed
  WER from 14.4 % to 15.6 % (noise at that size), so the gain can only be measured on the recordings
  (`scripts/stt-eval.cs --hint`, [ADR-015](../docs/adr/ADR-015-meeting-agent-vendors.md) IMP-001). Built
  2026-12-15 behind `Voice:TranscriptionHint` (off): project keys and people's names as Whisper's `prompt`.
  2026-12-16, the 71 recording lines read by Windows' synthetic voices (Helle, Mark; `notes/stt-eval/tts-commands/`),
  whisper-large-v3: issue keys heard 5/39 → 14/39, WER 21.2 % → 19.8 %. "Q12" became "kub 12", "midte" became
  "Mette", but "kub 21" once became "kub 1 og 20". On 3 s of room noise the hint echoes ("Kupro, Kupro, …" every
  time), so `WhisperNoise` now drops a transcript made only of hint words; dictation sends no hint, so a dictated
  lone name stays. Switch it on once real recordings confirm the gain.
- **Recent changes** (built 2026-12-15): the speaker's own voice changes of the last 5 minutes (at most 3, from the
  activity log, so only what was applied) reach the model as `recent`, for "den også" and "the same for". The prompt
  also says a word that sounds like a listed key, name, sprint or title is probably that one, misheard. Measure both
  with the voice eval and the recordings.

### 5. Not-understood stays useful (built 2026-12-18, see Progress)

When the reading is `none`, the card shows what was heard (already done) and, when the offline reader found a
near-miss (an intent without an issue, or an issue without an intent), a suggestion built from it ("Mente du: markér
KCM-1 som færdig?"), using existing i18n keys plus new ones in both locales.

The fixed examples are wrong today (owner, 2026-12-08): after "Navigér til importér projekt" the card answered 'Prøv
"flyt KUP-12 til næste sprint" eller "åbn KUP-12"'. The person asked for a page, and KUP-12 may not exist in their
workspace. Examples follow what was tried (a navigation word gets page examples such as "åbn indstillinger"), and
any key in them is a real one from the workspace, preferably the issue on screen.

## Testing

- Reader unit tests (`VoiceReaderTests`): every phrasing family in §1 has table tests in both languages, separate from
  the corpus, so a failure names the rule that broke.
- `VoiceEvalTests` offline mode in CI with the thresholds in §2.
- `VoiceTests` integration: model-said key outside the hints is resolved; disagreement is held; the floor still works
  when the model reads nothing or fails.
- Model mode run at least once per prompt change, its report committed with the PR that changes the prompt.

## Open questions

- A second AI provider as a fallback or waterfall (Corti, TensorX, or a self-hosted model on Hetzner GPUs)? See [052](052-ai-fallback.md). The
  2026-12-09 run hit Scaleway's 10 s client timeout on over 60 calls, mostly the model thinking (with reasoning off p95
  was 1.3 s). But on 2026-12-10 a bare "say ok" took 4 to 9 s, so Scaleway's latency itself varies a lot. Moved to
  [task 052](052-ai-fallback.md).
- Does Scaleway's Whisper endpoint accept `prompt`? If not, is the hint worth a different transcription route?
- Should people be able to send a not-understood utterance's text to Kupro, opt-in, to grow the corpus? Answered
  2026-12-14: yes, recording and text, one yes each time ([task 059](completed/059-voice-reports.md)).

## Manual steps

- Done 2026-12-08: the eval key (IAM application `kupro-voice-eval`, Generative APIs model access on the Kupro
  project only) and `KUPRO_VOICE_EVAL_*` are in `notes/voice-eval.env`.
- ~60 recorded commands from the owner, Danish and English, with the workspace keys and names in the fixture.
