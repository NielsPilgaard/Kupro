---
title: 'Task 051: Scoped API tokens for agents'
description: >-
  API tokens act with everything their owner may do. This task adds permission scopes (for example read-only, issues
  write, sprints, admin) so a person can give an agent exactly the access it needs, enforced the same way on REST, CLI
  and MCP. Thin draft: grill and expand before building.
status: 'Todo'
phase: 1
depends_on: ['002', '006']
purpose: 'Implementation spec for task 051.'
---

# Task 051: Scoped API tokens for agents

## TL;DR

- **Why**: a personal or agent token can do anything its owner can, including deleting projects. People want to hand
  an agent a key that can only read, or only work on issues, without trusting it with the whole workspace.
- **What**: a token carries a set of scopes. Each API operation needs a scope; a token without it gets `403`. The web app
  lets you pick scopes, and an agent name, when you create a token.
- **Where**: `Features/Tokens/` (entity, service, controller), `Auth/ApiTokenAuthenticationHandler.cs`, an
  authorization policy per scope on controllers and MCP tools, the CLI `token` commands, Settings → API tokens and
  agents.
- **Not**: per-project or per-issue permissions, custom roles for people, or changes to workspace member roles.
- **Status**: thin draft. Settle the open questions below (grill) before any code.

## Scope (sketch)

1. **ADR**: a new ADR, or an amendment to [ADR-005](../docs/adr/ADR-005-auth-keycloak.md), that fixes the scope list,
   how scopes combine with the member's role (a scope never grants more than the role), and how they are enforced.
2. **Model**: scopes stored on `ApiToken`; existing tokens migrate to "everything", so nothing breaks.
3. **Enforcement**: one check per operation, the same for REST and MCP ([ADR-001](../docs/adr/ADR-001-agent-parity.md)).
   An MCP tool the token can't use is left out of `tools/list`.
4. **Create flow**: REST, CLI (`kupro token create --scope …`) and MCP all accept scopes. The web app lets you choose
   personal or agent, the agent name, the workspace and the scopes. This is a new flow, so it starts as prototypes in
   `prototypes/agent-tokens/` (AGENTS.md rule 11).
5. **Visibility**: the token list shows each token's scopes; the activity log already names the agent.
6. **Tests**: integration tests that a token without a scope gets `403` on REST and can't see or call the matching MCP
   tool. Extend `tests/e2e/tests/agents.spec.ts` with a read-only token.

## Open questions (to grill)

- Which scopes? Coarse (`read`, `write`, `admin`) or by area (`issues`, `sprints`, `plan`, `time`, `meetings`,
  `imports`, `workspace`)? Is `read` implied by every write scope?
- Do OAuth sessions (remote MCP through Keycloak, the CLI sign-in) get scopes too, or only Kupro-issued tokens?
- Can scopes change after creation, or must you make a new token?
- Expiry: make tokens expire by default now that `ExpiresAt` exists?
- Does a scoped token count against the agent cap ([ADR-013](../docs/adr/ADR-013-seats-billing.md)) the same way?
- How does `kupro install mcp` choose scopes, if at all?
