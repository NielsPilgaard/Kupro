#!/usr/bin/env node
// Sends a critical alert through Grafana's kupro-email contact point when CD's rollback fails (ADR-023 §4): the one
// case that needs a person. Grafana's own Alertmanager takes no alerts over its API, so this uses the contact point
// test call that `go-live check --test-email` uses; the email looks like any other Kupro alert.
//
// Env: GRAFANA_URL, GRAFANA_DEPLOY_TOKEN (service account, Admin: reading the provisioned contact point needs it),
//      FAILED_TAG, LAST_GOOD_TAG, RUN_URL, APP_URL.

const { GRAFANA_URL, GRAFANA_DEPLOY_TOKEN, FAILED_TAG, LAST_GOOD_TAG, RUN_URL, APP_URL } = process.env;
if (!GRAFANA_URL || !GRAFANA_DEPLOY_TOKEN) {
    console.log("::error title=No rollback alert::GRAFANA_URL or GRAFANA_DEPLOY_TOKEN is not set, so no alert went out. GitHub's failed-run email is the only notice.");
    process.exit(1);
}
const headers = { Authorization: `Bearer ${GRAFANA_DEPLOY_TOKEN}`, "Content-Type": "application/json" };

async function call(method, p, body) {
    const res = await fetch(`${GRAFANA_URL}${p}`, { method, headers, body: body && JSON.stringify(body), signal: AbortSignal.timeout(30_000) });
    const text = await res.text();
    if (!res.ok) throw new Error(`${method} ${p}: ${res.status} ${text.slice(0, 300)}`);
    return text ? JSON.parse(text) : null;
}

const points = await call("GET", "/api/v1/provisioning/contact-points?name=kupro-email");
if (!points?.length) throw new Error("contact point kupro-email not found");
await call("POST", "/api/alertmanager/grafana/config/api/v1/receivers/test", {
    alert: {
        labels: { alertname: "Kupro rollback failed", severity: "critical", grafana_folder: "Kupro" },
        annotations: {
            summary: `CD could not roll production back to ${LAST_GOOD_TAG} after ${FAILED_TAG} failed.`,
            description: `Production (${APP_URL}) may be down or running a broken release. Run: ${RUN_URL}. ` +
                "Restore by hand: Actions → CD → Run workflow with a known good sha- tag, or see the deploy runbook.",
            runbook_url: `${RUN_URL}`,
        },
    },
    receivers: [{
        name: "kupro-email",
        grafana_managed_receiver_configs: points.map(p => ({ uid: p.uid, name: p.name, type: p.type, settings: p.settings, disableResolveMessage: true })),
    }],
});
console.log("Critical alert sent through kupro-email");
