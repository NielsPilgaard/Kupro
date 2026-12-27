#!/usr/bin/env bash
# Waits until production's /api/v1/status reports the commit of the given sha- tag (ADR-014 IMP-005) and Keycloak
# serves the realm that status names: Dokploy reports "done" once Compose ran, not once the new containers serve
# traffic, and Keycloak boots slower than the API. Gives up after 5 minutes.
#
#   APP_URL=https://app.kupro.dk scripts/deploy-wait.sh sha-<commit>
set -euo pipefail

sha="${1#sha-}"
: "${APP_URL:?}"
deadline=$(( $(date +%s) + 300 ))
until status=$(curl -sf --max-time 10 "$APP_URL/api/v1/status") && version=$(jq -r .version <<< "$status") && [[ "$version" == *"+$sha" ]]; do
  if (( $(date +%s) >= deadline )); then
    echo "::error title=Version not live::$APP_URL still reports ${version:-nothing} after 5 minutes, not +$sha"
    exit 1
  fi
  echo "Live version: ${version:-unreachable}, waiting for +$sha"
  sleep 5
done
echo "Live: $version"

authority=$(jq -er .authority <<< "$status")
until curl -sf --max-time 10 -o /dev/null "$authority"; do
  if (( $(date +%s) >= deadline )); then
    echo "::error title=Keycloak not ready::$authority does not answer 5 minutes after the deploy, so nobody can sign in"
    exit 1
  fi
  echo "Waiting for Keycloak at $authority"
  sleep 5
done
echo "Keycloak ready: $authority"
