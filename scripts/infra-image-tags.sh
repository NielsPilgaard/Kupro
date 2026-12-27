#!/usr/bin/env bash
# Tags for the Postgres, backup-agent and Keycloak images (ADR-016 §7), derived from their sources: they only change when
# those files change, so a normal deploy leaves the database and sign-in running. Prints KEY=value lines for $GITHUB_ENV.
#
#   scripts/infra-image-tags.sh [commit]    (default: HEAD)
#
# The backup-agent and Keycloak inputs must match what their Dockerfiles copy.
set -euo pipefail
shopt -s inherit_errexit

rev="${1:-HEAD}"

tag() {
  local path objects=() hashes
  for path in "$@"; do
    objects+=("$rev:$path")
  done
  hashes=$(git rev-parse "${objects[@]}")
  echo "src-$(sha1sum <<< "$hashes" | cut -c1-12)"
}

postgres=$(tag infrastructure/postgres)
agent=$(tag infrastructure/backup-agent global.json Directory.Build.props Directory.Packages.props)
keycloak=$(tag infrastructure/keycloak web/src/styles/tokens.css docs/design/brand/kupro-mark.svg \
  docs/design/brand/kupro-mark-dark.svg src/Kupro.AppHost/Realms/kupro-realm.json)
echo "POSTGRES_TAG=$postgres"
echo "BACKUP_AGENT_TAG=$agent"
echo "KEYCLOAK_TAG=$keycloak"
