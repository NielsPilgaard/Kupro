---
title: 'ADR-001: Agent Parity — One Service Layer, Four Surfaces'
status: 'Accepted'
date: '2026-10-03'
authors: 'Niels'
tags: ['architecture', 'api', 'cli', 'mcp', 'agents']
supersedes: ''
superseded_by: ''
description: >-
  Every user action is a method on a feature service. REST controllers, MCP tools and the web UI are thin adapters over
  it; the CLI is a client of the REST API. A CI parity test fails if an API operation lacks a CLI command or MCP tool.
---

# ADR-001: Agent Parity — One Service Layer, Four Surfaces

## TL;DR

- Business logic lives in one plain service per feature. Nothing else contains rules.
- REST controllers and MCP tools (hosted in the API process at `/mcp`) call those services directly.
- CLI is a .NET AOT binary using a client generated from the OpenAPI spec; `kupro mcp` exposes a local stdio MCP bridge.
- CI parity test: every OpenAPI `operationId` must map to a CLI command and an MCP tool (or be explicitly excluded).

## Status

**Accepted**

## Context

"Must be controllable entirely from an agent" is a core requirement. Parity rots fast if each surface is hand-built
without a check. Agents also need things humans don't: machine-readable output, stable IDs, idempotency, clear errors.

## Decision

- **Service layer is the command layer.** `IssueService.Create(...)`, `IssueService.Move(...)` etc.
- **REST** (`/api/v1/...`) is the canonical contract. OpenAPI generated from controllers.
- **MCP** server in the API process (streamable HTTP, OAuth via Keycloak, see [ADR-005](ADR-005-auth-keycloak.md)).
  Tools are coarse-grained to keep agent context small, e.g. `get_context`, `search_issues`, `get_issue`,
  `create_issues` (bulk), `update_issues` (bulk), `comment`, `list_sprints`, `get_plan`. The guard is the size of
  `tools/list`, not the number of tools (IMP-003).
- **CLI** `kupro` (alias TBD): resource-verb shape (`kupro issue create`, `kupro issue list --json`).
- **Agent ergonomics, everywhere**:
  - Human-readable stable IDs (`KEY-123`) accepted wherever an ID is.
  - Markdown in/out for descriptions and comments.
  - `Idempotency-Key` header on all mutations.
  - Bulk create/update endpoints.
  - Problem Details (RFC 9457) errors with stable `type` codes.
  - Actor attribution: activity log records "agent X on behalf of user Y" when a token is an agent token.

## Consequences

### Positive

- **POS-001**: Parity is enforced by CI, not discipline.
- **POS-002**: Agents are a first-class audience; doubles as a great public API.

### Negative

- **NEG-001**: Every feature costs three adapters (controller, MCP tool, CLI command). Mitigated by keeping adapters trivial.
- **NEG-002**: MCP tool design (granularity) needs care; too many tools degrades agent performance.

## Alternatives Considered

### Generate CLI + MCP fully from OpenAPI

- **ALT-001**: **Description**: Auto-generate MCP tools and CLI commands 1:1 from operations.
- **ALT-002**: **Rejection Reason**: 1:1 mapping produces too many fine-grained tools; agent UX suffers. Generate the client, hand-write the thin surface.

### CLI talks to DB or embeds services

- **ALT-003**: **Rejection Reason**: Breaks SaaS model and auth; CLI must be a pure API client.

## Implementation Notes

- **IMP-001**: Parity test reads OpenAPI doc + MCP tool registry + CLI command tree; an `[NoAgentSurface("reason")]` attribute opts out.
- **IMP-002**: CLI output: table for TTY, JSON when `--json` or stdout is not a TTY.
- **IMP-003**: No size limit on `tools/list` since 2026-12-25: a tool that agents use right the first time is worth more
  than the tokens its description costs. Before that it was a count (20, task 031), then 19 KB (2026-12-18). Clients
  with tool search or code mode load a definition only when it's needed. Write what helps an agent choose and use the
  tool, and leave out filler. A tool of its own is now preferred over one more action
  on an existing tool when it is clearer or safer to approve (e.g. a destructive action,
  [task 060](../../tasks/completed/060-delete-issue.md) D7). Consolidation still applies when tools overlap. History: task 031
  cut the count to 19; `get_context` replaced `get_me`, `list_workspaces`, `list_projects`, `list_members` and
  `list_labels`; `get_issue` takes up to 20 `keys` and replaced `get_issue_activity`. Import
  adds a read-only `imports` tool (20, [ADR-019](ADR-019-import.md)). Time registration merges `relate_issues` and
  `unrelate_issues` into `relations` and adds `time` (still 20, [ADR-021](ADR-021-time-registration.md)); the optional
  `workspace` parameter has no per-tool description, since the server instructions explain it (IMP-004). Deleting an
  issue is a tool of its own, `delete_issue`, and so is reading an old description or a diff, `get_issue_version`.
  `decisions` proposes, changes, decides and reopens; reading them is part of `get_issue`. A review is read and handed
  in with two tools, `get_review` and `submit_review`, so a client can allow the first without asking; `comment` resolves
  a finding.
  Responses do have byte limits, which the MCP test holds on a dataset of 1,000 dated epics and 300 tasks: default `get_plan` 10 KB, default `search_issues` 4 KB,
  `update_issues` with 100 rows 15 KB, `get_context` 6 KB. MCP list responses are compact rows
  (`McpViews`), with `fields` for the rest; `get_plan` defaults to a summary, and REST to the full view.
- **IMP-004**: `tools/list` sends `ttlMs: 3600000`, `cacheScope: private`, and sorts tools by name, so the list is
  byte-identical across instances: text repeated in every tool's schema belongs in the server instructions, and the
  filter strips `"default": null` and `null` types, since an optional parameter already says it can be left out. Clients
  on the 2025-11-25 protocol ignore the field.
- **IMP-005**: Discovery on the app origin, anonymous: `/.well-known/mcp.json` (MCP server card with every tool) and
  `/llms.txt` (how to connect, tokens, the tool list), built from the registered tools by `DiscoveryController`, plus
  `/openapi/v1.json`. They are not API operations, so they stay out of OpenAPI and the parity test. The public site has
  its own ([ADR-017](ADR-017-public-site.md)).

## Related Decisions

- [ADR-002](ADR-002-backend-stack.md) — controllers and services
- [ADR-005](ADR-005-auth-keycloak.md) — tokens for CLI and MCP
- [ADR-018](ADR-018-cli-distribution.md) — how the CLI is installed and MCP is set up
- [ADR-019](ADR-019-import.md) — import surfaces, MCP read-only
- [ADR-021](ADR-021-time-registration.md) — a `time` MCP tool in the budget, export kept off MCP
