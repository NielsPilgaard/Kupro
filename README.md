<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/design/brand/kupro-mark-dark.svg">
    <img src="docs/design/brand/kupro-mark.svg" width="72" height="72" alt="Kupro">
  </picture>
</p>

<h1 align="center">Kupro</h1>

<p align="center">
  An issue tracker and delivery planner that agents can drive as well as people can.<br>
  Fast, simple, and built in Denmark on European infrastructure.
</p>

<p align="center">
  <a href="https://github.com/NielsPilgaard/Kupro/actions/workflows/ci.yml"><img src="https://github.com/NielsPilgaard/Kupro/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
</p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/board-dark.png">
  <img src="docs/images/board-light.png" alt="A sprint board in Kupro with issues in Todo, In Progress, In Review and Done">
</picture>

## Why Kupro

An alternative to Jira, Azure DevOps, Linear, Trello and Monday, for teams that want:

- **Agents as teammates.** Everything you can do in the UI, an agent can do through the REST API, the `kupro` CLI or
  MCP. A CI test fails when one of them falls behind.
- **Speed.** Every action answers in under 500 ms at p99, and the UI updates before the server replies.
- **Planning that works.** The delivery plan shows every project's epics and features over the year, with their
  estimates, and whether the people you have can deliver it. Focus on one epic to plan it in detail.
- **A meeting agent** (in progress). Start it in standup; it listens and proposes the ticket changes it hears. You
  approve them, or let it apply them directly.
- **Simplicity.** One fixed workflow, effort in hours, no custom-field sprawl. Features are cut before they confuse.
- **Sovereignty.** Every vendor that touches your data is European ([vendor register](docs/adr/ADR-006-eu-vendor-policy.md#vendor-register)).
  English and Danish UI.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/plan-dark.png">
  <img src="docs/images/plan-light.png" alt="The delivery plan: epics and features per project over eight months, with milestones and a capacity bar per month">
</picture>

## Quickstart

Prerequisites: [.NET 11 SDK](https://dot.net), [Bun](https://bun.sh) 1.4, Docker.

```sh
dotnet tool restore   # installs the pinned Aspire CLI and dotnet-ef
dotnet aspire run     # starts Postgres, Keycloak, the API, the web app and the Aspire dashboard
```

Open the `web` URL from the dashboard (the terminal prints its address) and sign in as `dev@kupro.local` / `dev`.
`operator@kupro.local` / `operator` has the operator role, for the backoffice at `/operator`.
Keycloak's and the app's emails, such as password resets and waitlist links, land in Mailpit at http://localhost:8125.

Keycloak imports the realm only into an empty `kupro-keycloak-data` volume. To pick up realm file changes, remove
that volume; the dev users keep their ids, so existing dev data stays linked.

Want something to look at? [`scripts/demo-seed.ps1`](scripts/demo-seed.ps1) creates the workspace from the
screenshots above through the CLI.

## Connect an agent

```sh
curl -fsSL https://kupro.dk/install.sh | sh  # Windows: irm https://kupro.dk/install.ps1 | iex
kupro install mcp                             # signs in, then sets up every agent client it finds, with the Kupro skill
kupro issue list --state todo                 # tables in a terminal, JSON when piped or with --json
```

`kupro install mcp` knows Claude Code, Claude Desktop, Cursor, VS Code, Codex and pi; `--remote` writes the server's URL
instead of the local bridge, `--dry-run` shows what would change, and `kupro uninstall mcp` takes it all out again. Any
other MCP client can run `kupro mcp` over stdio, or use `<your app>/mcp` directly. Parity between the UI, API, CLI and
MCP is a project rule ([ADR-001](docs/adr/ADR-001-agent-parity.md)).

The CLI talks to the hosted app by default. Against your own server or a local one, pass `--url` once:
`kupro login --url http://localhost:5239` stores it. For a local run of `src/Kupro.Cli`, set `KUPRO_URL` instead.

## Self-hosting

The [license](#license) lets you run Kupro yourself, for your own team or company. The production stack is the generated
[deploy/docker-compose.yaml](deploy/docker-compose.yaml): Postgres with continuous backups, Keycloak, the API, the web
app and a Grafana-based observability stack. The [deploy runbook](docs/runbooks/deploy.md) describes how we run it on
a single VPS; adapt it to your setup. `dotnet aspire deploy` runs the same stack locally.

There are no releases, support or upgrade guarantees yet. The meeting agent and outgoing email need API keys from
their EU vendors ([ADR-015](docs/adr/ADR-015-meeting-agent-vendors.md)). A hosted version is planned.

## Repo layout

| Path | What |
|---|---|
| `src/Kupro.AppHost` | Aspire topology for local dev and the production compose file |
| `src/Kupro.Api` | REST API, MCP server, feature services, EF Core |
| `src/Kupro.Cli` | The `kupro` CLI |
| `web/` | React SPA (Bun, Vite); API client generated from `openapi/kupro.json` |
| `site/` | Public website (Astro) |
| `infrastructure/` | Keycloak theme, backup agent, observability config |
| `deploy/` | Generated by `aspire publish -o deploy`; don't edit by hand |
| `tests/` | xUnit + Testcontainers integration tests; Playwright end-to-end tests in `tests/e2e` |
| `docs/` | [Product](docs/product.md), [architecture decisions](docs/adr/INDEX.md), [design guide](docs/design-guide.md), runbooks |
| `tasks/` | Numbered task specs; build order in [tasks/INDEX.md](tasks/INDEX.md) |

## Contributing

Bug reports, ideas and pull requests are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) first: it covers setup, the
project rules, the checks to run and the [CLA](CLA.md). Report security issues privately ([SECURITY.md](SECURITY.md)).
Everyone follows the [Code of Conduct](CODE_OF_CONDUCT.md).

## License

Copyright (C) 2026 Niels Pilgaard Grøndahl, trading as Pilgaard Development.

Kupro is source available under the [Functional Source License 1.1](LICENSE) (FSL-1.1-ALv2). You may read, change and
contribute to the code, self-host it, and use it inside your company, for free. You may not offer Kupro, or something
substantially like it, to others as a commercial product or service. Each version becomes
[Apache-2.0](https://www.apache.org/licenses/LICENSE-2.0) two years after it is published. Third-party files keep their
own licenses. Why: [ADR-024](docs/adr/ADR-024-licensing-fsl.md).

Versions published before the switch to the FSL were under the GNU Affero General Public License v3.0 and stay under it.
