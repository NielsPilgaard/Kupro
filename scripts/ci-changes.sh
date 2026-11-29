#!/usr/bin/env bash
# Which CI jobs a change needs (ci.yml, ADR-023). Reads changed paths on stdin, prints KEY=true|false lines for
# $GITHUB_OUTPUT. Anything it doesn't know runs everything, so a new folder is tested until it gets a rule here.
#
#   git diff --name-only "$base" HEAD | scripts/ci-changes.sh
set -euo pipefail

other=false web=false site=false grafana=false
while IFS= read -r path; do
  [ -z "$path" ] && continue
  case "$path" in
    # Astro builds Markdown pages too.
    site/*) site=true ;;
    # Read by a build or test despite living with the docs: the CLI's skill, the snapshot schema, the brand marks.
    src/*.md | docs/*.json | docs/design/brand/*) other=true ;;
    # No job reads these.
    *.md | docs/* | tasks/* | notes/* | prototypes/* | LICENSE | .github/ISSUE_TEMPLATE/*) ;;
    web/*) web=true ;;
    infrastructure/observability/*) grafana=true ;;
    *) other=true ;;
  esac
done

# The site uses the web app's tokens; E2E runs the web image against everything else.
echo "dotnet=$other"
echo "cli=$other"
echo "web=$([ "$web" = true ] || [ "$other" = true ] && echo true || echo false)"
echo "site=$([ "$site" = true ] || [ "$web" = true ] || [ "$other" = true ] && echo true || echo false)"
echo "grafana=$([ "$grafana" = true ] || [ "$other" = true ] && echo true || echo false)"
echo "e2e=$([ "$web" = true ] || [ "$other" = true ] && echo true || echo false)"
