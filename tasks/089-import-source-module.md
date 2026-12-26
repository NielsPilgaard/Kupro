---
title: 'Task 089: One module per import source'
description: >-
  What an import source is called, what it needs to connect and how its data maps by default is spread over the import
  library, the API, the CLI and the web. Each source describes itself once. Waits for the next new source.
status: 'Todo: start with the next new import source'
phase: 1
depends_on: ['023', '084']
purpose: 'Implementation spec for task 089.'
---

# Task 089: One module per import source

## TL;DR

- **Why**: a new source means edits in about six places outside its connector, and nothing fails when one is missed.
- **What**: each source has one description: name, what it needs (address, credentials), how to make its connector, and its
  default mapping. The API and the CLI read it instead of switching on the kind.
- **Where**: `src/Kupro.Import/`, `Features/Imports/ImportSources.cs`, `ImportDescription.cs`, `ImportMapping.cs`,
  `src/Kupro.Cli/Commands/ImportCommands.cs`.
- **When**: together with the next new source. The seven that exist work, so the change alone brings users nothing.
- **Not**: a plugin system, changes to `ISourceConnector`, or the web's logos and texts.

## Scope

- The default mapping rules move next to the connector whose values they depend on (Azure DevOps process names, Trello's
  checklist items). They return issue types and states, which are API types, so either the library gets neutral ones or
  the API keeps a small translation. Decide this first; the library must stay AOT-safe for the CLI.
- `ImportSources`, `SourceName`, `Propose` and the CLI's command list and connector switch loop over the sources.
- `web/src/features/imports/sources.ts` keeps its marks and order. A test checks that it lists the same kinds.
- Fix on the way: the web shows the `--local` help only for Azure DevOps and Jira, though the CLI also supports it for
  self-hosted YouTrack and GitHub Enterprise; the CLI offers `--url` for Trello, which ignores it.

## Acceptance criteria

- [ ] Adding a source touches its own folder, one registration, and the web's mark and texts.
- [ ] Existing imports, commands and API responses are unchanged, apart from the two fixes.

## Testing

- One contract test that runs for every source: describe, propose a mapping, plan.
