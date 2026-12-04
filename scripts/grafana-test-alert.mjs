// Sends one alert through a Grafana contact point, as its "Test" button does. Grafana 13 answers the legacy
// /api/alertmanager/grafana/config/api/v1/receivers/test with 410 Gone; this uses the receiver resource API that
// replaces it (apps/alerting/notifications/kinds/receiver.cue in Grafana's source, route "test" on receivers v1beta1).
// Grafana's own Alertmanager takes no alerts over its API, so this is how a script raises one (ADR-023 IMP-007).
// Used by scripts/deploy-alert.mjs and the go-live kit's `check --test-email`.

const API = "/apis/notifications.alerting.grafana.app/v1beta1/namespaces/default/receivers";

async function call(grafanaUrl, headers, method, path, body) {
    const res = await fetch(`${grafanaUrl}${path}`, {
        method,
        headers: { ...headers, "Content-Type": "application/json", Accept: "application/json" },
        body: body && JSON.stringify(body),
        signal: AbortSignal.timeout(30_000),
    });
    const text = await res.text();
    if (!res.ok) throw new Error(`${method} ${path}: ${res.status} ${text.slice(0, 300)}`);
    return text ? JSON.parse(text) : null;
}

/**
 * Sends `alert` ({ labels, annotations }) to every integration of the contact point titled `contactPoint` in org 1.
 * `headers` carries the auth (a service account token or basic auth). Throws when Grafana reports a failure.
 */
export async function sendTestAlert(grafanaUrl, headers, contactPoint, alert) {
    const receivers = await call(grafanaUrl, headers, "GET", API);
    const receiver = receivers.items?.find(r => r.spec?.title === contactPoint);
    if (!receiver) throw new Error(`contact point ${contactPoint} not found`);
    for (const integration of receiver.spec.integrations ?? []) {
        const result = await call(grafanaUrl, headers, "POST", `${API}/${encodeURIComponent(receiver.metadata.name)}/test`, { integration, alert });
        if (result?.status !== "success") throw new Error(`${contactPoint} (${integration.type}): ${result?.error ?? JSON.stringify(result)}`);
    }
}
