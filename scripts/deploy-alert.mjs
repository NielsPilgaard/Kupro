#!/usr/bin/env node
// Sends a critical alert through Grafana's kupro-email contact point when CD's rollback fails (ADR-023 §4): the one
// case that needs a person. It goes through the contact point's test call (scripts/grafana-test-alert.mjs), so the
// email looks like any other Kupro alert but is not listed in Grafana (ADR-023 IMP-007).
//
// Env: GRAFANA_URL, GRAFANA_DEPLOY_TOKEN (service account, Admin: it reads and tests the receiver),
//      FAILED_TAG, LAST_GOOD_TAG, RUN_URL, APP_URL.

import { sendTestAlert } from "./grafana-test-alert.mjs";

const { GRAFANA_URL, GRAFANA_DEPLOY_TOKEN, FAILED_TAG, LAST_GOOD_TAG, RUN_URL, APP_URL } = process.env;
if (!GRAFANA_URL || !GRAFANA_DEPLOY_TOKEN) {
    console.log("::error title=No rollback alert::GRAFANA_URL or GRAFANA_DEPLOY_TOKEN is not set, so no alert went out. GitHub's failed-run email is the only notice.");
    process.exit(1);
}

await sendTestAlert(GRAFANA_URL, { Authorization: `Bearer ${GRAFANA_DEPLOY_TOKEN}` }, "kupro-email", {
    labels: { alertname: "Kupro rollback failed", severity: "critical", grafana_folder: "Kupro" },
    annotations: {
        summary: `CD could not roll production back to ${LAST_GOOD_TAG} after ${FAILED_TAG} failed.`,
        description: `Production (${APP_URL}) may be down or running a broken release. Run: ${RUN_URL}. ` +
            "Restore by hand: Actions → CD → Run workflow with a known good sha- tag, or see the deploy runbook.",
        runbook_url: `${RUN_URL}`,
    },
});
console.log("Critical alert sent through kupro-email");
