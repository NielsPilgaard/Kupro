#!/usr/bin/env bash
# Which CI jobs a change needs (ci.yml, ADR-023). Reads changed paths on stdin, prints KEY=true|false lines for
# $GITHUB_OUTPUT. Anything it doesn't know runs everything, so a new folder is tested until it gets a rule here.
#
#   git diff --name-only "$base" HEAD | scripts/ci-changes.sh
set -euo pipefail

other=false server=false cli=false web=false site=false feedback=false grafana=false
while IFS= read -r path; do
  [ -z "$path" ] && continue
  case "$path" in
    # Astro builds Markdown pages too.
    site/*) site=true ;;
    # Read by a build or test despite living with the docs: the CLI's skill, the snapshot schema, the brand marks.
    src/*.md | docs/*.json | docs/design/brand/*) other=true ;;
    # No job reads these.
    *.md | docs/* | tasks/* | notes/* | prototypes/* | LICENSE | .github/ISSUE_TEMPLATE/* | .coderabbit.yaml) ;;
    # Workflows no CI job calls; they run on the PR that changes them.
    .github/workflows/cla.yml | .github/workflows/changelog.yml | .github/workflows/dependency-review.yml) ;;
    # The CLI and what it links: the native builds as well as .NET and E2E.
    src/Kupro.Cli/* | src/Kupro.Import/*) cli=true ;;
    # Server code and the Keycloak image: .NET and E2E only. The CLI links neither, and an API change that alters the
    # contract also changes openapi/, which runs everything.
    src/Kupro.Api/* | src/Kupro.ServiceDefaults/* | src/Kupro.AppHost/* | infrastructure/keycloak/*) server=true ;;
    # .NET and web tests both read these.
    web/src/features/plan/demand.cases.json) server=true web=true ;;
    web/*) web=true ;;
    # The widget package builds and tests on its own; the web image serves its build at /feedback/, hence E2E.
    packages/feedback/*) feedback=true ;;
    infrastructure/observability/*) grafana=true ;;
    *) other=true ;;
  esac
done

any() { for flag in "$@"; do [ "$flag" = true ] && { echo true; return; }; done; echo false; }

# The site uses the web app's tokens; E2E runs the web image against everything else.
echo "dotnet=$(any "$other" "$server" "$cli")"
echo "cli=$(any "$other" "$cli")"
echo "web=$(any "$other" "$web")"
echo "site=$(any "$other" "$web" "$site")"
echo "feedback=$(any "$other" "$feedback")"
echo "grafana=$(any "$other" "$grafana")"
echo "e2e=$(any "$other" "$web" "$server" "$cli" "$feedback")"
