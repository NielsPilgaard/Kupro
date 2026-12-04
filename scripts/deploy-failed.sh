#!/usr/bin/env bash
# After a failed CD run (ADR-023 §4, task 039): opens an issue with the failed step and links, and a revert PR for the
# commits between the last good release and the failed one, with auto-merge on, so it lands through the merge gate.
#
# Env: FAILED_TAG, LAST_GOOD_TAG (may be empty), FAILED_STEP, ROLLBACK (success|failure|skipped), ROLLBACK_SMOKE
#      (passed|skipped), ALERT (the rollback alert step's outcome), REVERT (true when the release failed deploy, smoke
#      or bake), RUN_URL,
#      GH_TOKEN (DEPLOY_BOT_TOKEN: a PR opened with GITHUB_TOKEN would not run CI), GITHUB_REPOSITORY,
#      optional GRAFANA_URL and LIVE_SINCE (unix seconds) for dashboard links.
# Run from a checkout with full history.
set -euo pipefail
shopt -s inherit_errexit

: "${FAILED_TAG:?}" "${FAILED_STEP:?}" "${ROLLBACK:?}" "${RUN_URL:?}" "${GH_TOKEN:?DEPLOY_BOT_TOKEN is not set}" "${GITHUB_REPOSITORY:?}"
LAST_GOOD_TAG="${LAST_GOOD_TAG:-}"
failed="${FAILED_TAG#sha-}"
good="${LAST_GOOD_TAG#sha-}"
short="${failed:0:7}"
# DEPLOY_GIT_REMOTE: another remote, for a dry run against a local repository.
remote="${DEPLOY_GIT_REMOTE:-https://x-access-token:${GH_TOKEN}@github.com/${GITHUB_REPOSITORY}.git}"

git fetch --quiet "$remote" main
main=$(git rev-parse FETCH_HEAD)

case "$ROLLBACK:${ROLLBACK_SMOKE:-}:${ALERT:-}" in
  success:passed:*) rollback="Rolled back to \`$LAST_GOOD_TAG\`; it passed the smoke tests again." ;;
  success:*) rollback="Rolled back to \`$LAST_GOOD_TAG\` and its version is live; smoke tests not run (no smoke user)." ;;
  failure:*:success) rollback="**The rollback to \`$LAST_GOOD_TAG\` failed too.** A critical alert went out through Grafana; production needs a person." ;;
  failure:*) rollback="**The rollback to \`$LAST_GOOD_TAG\` failed too, and the critical alert could not be sent** (see the run). Production needs a person." ;;
  *)
    if [ "${REVERT:-}" != true ]; then
      rollback="Not rolled back: deploy, smoke and bake did not fail (the run summary says whether smoke and bake ran), so the release stays live."
    elif [ -z "$good" ]; then
      rollback="Not rolled back: there is no \`LAST_GOOD_TAG\` yet (ADR-023 IMP-003)."
    elif [ "$good" = "$failed" ]; then
      rollback="Not rolled back: \`LAST_GOOD_TAG\` is this release (a redeploy of it), so there is nothing older to go to."
    else
      rollback="Not rolled back (see the run)."
    fi ;;
esac

# A revert only makes sense for main's own history after the last good release, not for a manual deploy of an old tag.
commits=""
if [ -n "$good" ] && [ "$good" != "$failed" ] && git merge-base --is-ancestor "$good" "$failed" 2>/dev/null; then
  commits=$(git log --no-merges --format='- %h %s' "$good..$failed")
fi
if [ "${REVERT:-}" != true ]; then
  revert="Not opened: the release did not fail deploy, smoke or bake."
elif [ -n "$commits" ] && git merge-base --is-ancestor "$failed" "$main"; then
  open=$(gh pr list --repo "$GITHUB_REPOSITORY" --label auto-revert --state open --json url --jq '.[0].url // ""')
  if [ -n "$open" ]; then
    # A commit merged during a rollback fails the same way; the open revert ends it (ADR-023 §4).
    revert="Not opened: revert PR $open is still open."
  else
    git config user.name "github-actions[bot]"
    git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
    branch="revert/deploy-$short"
    git checkout --quiet -B "$branch" "$main"
    if git revert --no-edit --no-merges "$good..$failed" > /dev/null 2>&1; then
      # ADR-023 §3: Keycloak migrates its tables and Postgres holds the data, so their images never go back, not even
      # through the revert: CI would build them from the reverted sources and CD would deploy them on the new data.
      # The rollback left the failed release's Keycloak and Postgres running, so they keep the failed release's sources,
      # not main's: a later commit on main may have moved them back too. Keycloak's version is its Dockerfile's FROM;
      # the theme and the realm it also copies touch no tables (the realm is imported only once).
      kept=""
      for path in infrastructure/keycloak/Dockerfile infrastructure/postgres; do
        if ! git diff --quiet "$failed" HEAD -- "$path"; then
          # restore, unlike checkout, also removes files added after the failed release: the Postgres tag hashes the tree.
          git restore --source="$failed" --staged --worktree -- "$path"
          kept+=" \`$path\`"
        fi
      done
      if [ -n "$kept" ]; then
        git commit --quiet -m "revert: keep the deployed Keycloak and Postgres images (ADR-023)"
        kept=$'\n\n'"Kept as deployed, since those images can't go back (ADR-023 §3):$kept."
      fi
      gh label create auto-revert --repo "$GITHUB_REPOSITORY" --color B60205 \
        --description "Opened by CD after a failed deploy (ADR-023)" --force > /dev/null
      body=$(printf 'CD failed at **%s** for `%s` (%s). This reverts what main gained since the last good release `%s`:\n\n%s%s\n\nIt merges by itself once CI passes. To keep a change, push a fix to main instead and close this PR.\n' \
        "$FAILED_STEP" "$FAILED_TAG" "$RUN_URL" "$LAST_GOOD_TAG" "$commits" "$kept")
      # Each failure here is reported in the issue rather than stopping the script before it.
      if ! git push --quiet --force "$remote" "HEAD:refs/heads/$branch"; then
        revert="Not opened: the push of \`$branch\` was refused. A revert that touches \`.github/workflows/\` needs DEPLOY_BOT_TOKEN with Workflows: write."
      elif ! url=$(gh pr create --repo "$GITHUB_REPOSITORY" --base main --head "$branch" --label auto-revert \
                   --title "revert: changes since $LAST_GOOD_TAG (deploy of $short failed)" --body "$body"); then
        revert="Not opened: creating the PR failed; branch \`$branch\` is pushed."
      else
        gh pr merge --repo "$GITHUB_REPOSITORY" --auto --squash "$url" \
          || echo "::warning title=Auto-merge not set::Turn on auto-merge for the repository (task 039 manual steps), then on $url"
        revert="$url (merges by itself once CI passes)"
      fi
    else
      git revert --abort 2>/dev/null || true
      revert="Not opened: the commits do not revert cleanly onto main. Revert by hand or push a fix."
    fi
  fi
else
  revert="Not opened: no last good release before \`$FAILED_TAG\` on main."
fi

links="- [CD run and its summary]($RUN_URL)"
if [ -n "${GRAFANA_URL:-}" ]; then
  from=$(( (${LIVE_SINCE:-$(date +%s)} - 900) * 1000 ))
  links+=$'\n'"- Grafana: [Health]($GRAFANA_URL/d/kupro-health?from=$from&to=now) · [Errors & logs]($GRAFANA_URL/d/kupro-errors?from=$from&to=now)"
fi

gh label create deploy-failed --repo "$GITHUB_REPOSITORY" --color B60205 \
  --description "Opened by CD when a deploy fails (ADR-023)" --force > /dev/null
issue=$(gh issue create --repo "$GITHUB_REPOSITORY" --label deploy-failed \
  --title "Deploy of $short failed at: $FAILED_STEP" \
  --body "$(printf -- '- **Failed step**: %s\n- **Release**: `%s`\n- **Rollback**: %s\n- **Revert PR**: %s\n\n%s\n\nCommits since the last good release:\n\n%s\n' \
    "$FAILED_STEP" "$FAILED_TAG" "$rollback" "$revert" "$links" "${commits:-(none)}")")
echo "Issue: $issue"
echo "Revert: $revert"
{
  echo "- Issue: $issue"
  echo "- Revert PR: $revert"
} >> "${GITHUB_STEP_SUMMARY:-/dev/null}"
