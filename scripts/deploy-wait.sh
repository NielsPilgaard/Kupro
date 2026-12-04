#!/usr/bin/env bash
# Waits until production's /api/v1/status reports the commit of the given sha- tag (ADR-014 IMP-005): Dokploy reports
# "done" once Compose ran, not once the new API serves traffic. Gives up after 5 minutes.
#
#   APP_URL=https://app.kupro.dk scripts/deploy-wait.sh sha-<commit>
set -euo pipefail

sha="${1#sha-}"
: "${APP_URL:?}"
deadline=$(( $(date +%s) + 300 ))
until version=$(curl -sf --max-time 10 "$APP_URL/api/v1/status" | jq -r .version) && [[ "$version" == *"+$sha" ]]; do
  if (( $(date +%s) >= deadline )); then
    echo "::error title=Version not live::$APP_URL still reports ${version:-nothing} after 5 minutes, not +$sha"
    exit 1
  fi
  echo "Live version: ${version:-unreachable}, waiting for +$sha"
  sleep 5
done
echo "Live: $version"
