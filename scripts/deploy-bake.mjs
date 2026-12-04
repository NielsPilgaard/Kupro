#!/usr/bin/env node
// CD's bake (ADR-023 §4, task 039): watches production through the Grafana API for a while after a deploy and exits
// non-zero when a gate in infrastructure/observability/deploy-gates.yaml is crossed, which makes cd.yml roll back.
//
// Required env vars:
//   GRAFANA_URL           — e.g. https://grafana.kupro.dk (no trailing slash)
//   GRAFANA_DEPLOY_TOKEN  — a Grafana service account token (Viewer can read; cd.yml also posts alerts with it)
//   LIVE_SINCE            — unix seconds when the new version first answered /api/v1/status
//   DEPLOY_SINCE          — unix seconds when the deploy started (restarts are counted from here)
//   IMAGE_TAG             — the deployed sha- tag (restarts count only this version's starts)
// Optional:
//   BAKE_MINUTES          — overrides bake_minutes (e.g. 0 for one check)
//   DEPLOY_GATES          — path of the gates file
//
// Numbers come from the request log in Loki, the same queries as the Health dashboard
// (infrastructure/observability/build_dashboards.py).

import { appendFileSync, readFileSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const { GRAFANA_URL, GRAFANA_DEPLOY_TOKEN, LIVE_SINCE, DEPLOY_SINCE, IMAGE_TAG, GITHUB_STEP_SUMMARY, GITHUB_ACTIONS } = process.env;
if (!GRAFANA_URL) throw new Error("GRAFANA_URL is not set");
if (!GRAFANA_DEPLOY_TOKEN) throw new Error("GRAFANA_DEPLOY_TOKEN is not set");
if (!LIVE_SINCE || !/^\d+$/.test(LIVE_SINCE)) throw new Error("LIVE_SINCE must be unix seconds");
if (!/^\d+$/.test(DEPLOY_SINCE ?? "")) throw new Error("DEPLOY_SINCE must be unix seconds");
if (!/^sha-[0-9a-f]{7,40}$/.test(IMAGE_TAG ?? "")) throw new Error("IMAGE_TAG must be a sha- tag");

/** Flat `key: value` lines; numbers become numbers. */
function parseGates(text) {
    const gates = {};
    for (const raw of text.split("\n")) {
        const line = raw.replace(/\s+#.*$/, "").trim();
        if (!line || line.startsWith("#")) continue;
        const colon = line.indexOf(":");
        if (colon === -1) throw new Error(`deploy-gates.yaml: not a key: value line: ${raw}`);
        const value = line.slice(colon + 1).trim();
        gates[line.slice(0, colon).trim()] = value !== "" && !Number.isNaN(Number(value)) ? Number(value) : value;
    }
    for (const key of ["bake_minutes", "interval_seconds", "max_error_rate", "min_requests", "max_p95_ms", "max_restarts"]) {
        if (typeof gates[key] !== "number") throw new Error(`deploy-gates.yaml: ${key} must be a number`);
    }
    return gates;
}

const gates = parseGates(readFileSync(process.env.DEPLOY_GATES ?? path.join(ROOT, "infrastructure/observability/deploy-gates.yaml"), "utf8"));
const bakeMinutes = process.env.BAKE_MINUTES ? Number(process.env.BAKE_MINUTES) : gates.bake_minutes;
const ignored = new Set(String(gates.ignore_alerts ?? "").split(",").map(s => s.trim()).filter(Boolean));
const liveSince = Number(LIVE_SINCE);
const deploySince = Number(DEPLOY_SINCE);

// The deployed version only (service.version is 1.0.0+<sha>): the previous release's requests and starts never count,
// whatever the runner's and the VPS's clocks say.
const VERSION = ` | service_version=~".+[+]${IMAGE_TAG.slice(4)}"`;
// Same selectors as build_dashboards.py, plus VERSION: REAL (matched API requests) and WARM (reused connections).
const API = '{service_namespace="kupro", service_name="api"}';
const REAL = `${API}${VERSION} | scope_name="Microsoft.AspNetCore.HttpLogging.HttpLoggingMiddleware" | Route!="" | Route!="(unmatched)"`;
const WARM = ' | RequestId!~".*:00000001"';
// Restarts: a start after the version's first logged request since the deploy began is always a restart, since the
// version was serving by then; of the starts before it, the first is the deploy's own and any more are restarts. When
// Dokploy left an unchanged container running (a deploy of the live tag), its requests come first and every start
// counts. Both timestamps come from the API's own log, so the runner's clock only sets where the search begins: a
// minute before the deploy did, in case the VPS's clock runs behind.
const STARTED = `${API}${VERSION} | scope_name="Microsoft.Hosting.Lifetime" |= "Application started"`;
const ANY_REQUEST = `${API}${VERSION} | scope_name="Microsoft.AspNetCore.HttpLogging.HttpLoggingMiddleware"`;
const DEPLOY_SKEW_S = 60;
// Requests are judged from LIVE_SINCE, a few seconds early in case the VPS's clock runs behind; VERSION keeps the
// previous release's out.
const LIVE_SKEW_S = 5;

const headers = { Authorization: `Bearer ${GRAFANA_DEPLOY_TOKEN}`, Accept: "application/json" };
const sleep = ms => new Promise(r => setTimeout(r, ms));

async function grafana(p) {
    const res = await fetch(`${GRAFANA_URL}${p}`, { headers, signal: AbortSignal.timeout(20_000) });
    if (!res.ok) throw new Error(`GET ${p.split("?")[0]}: ${res.status} ${(await res.text()).slice(0, 200)}`);
    return res.json();
}

/** One number from an instant Loki query: the largest series value, or 0 when there is no series. */
async function loki(query, now) {
    const qs = new URLSearchParams({ query, time: String(now) });
    const body = await grafana(`/api/datasources/proxy/uid/loki/loki/api/v1/query?${qs}`);
    const values = (body.data?.result ?? []).map(r => Number(r.value?.[1])).filter(Number.isFinite);
    return values.length ? Math.max(...values) : 0;
}

/** Timestamps (ns, as BigInt) of the log lines a query matches between two unix seconds, oldest first. */
async function lines(query, from, to, limit) {
    const qs = new URLSearchParams({ query, start: `${from}000000000`, end: `${to}000000000`, limit: String(limit), direction: "forward" });
    const body = await grafana(`/api/datasources/proxy/uid/loki/loki/api/v1/query_range?${qs}`);
    return (body.data?.result ?? []).flatMap(r => (r.values ?? []).map(v => BigInt(v[0]))).sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
}

/** Grafana-managed alerts that are firing now. */
async function firingAlerts() {
    const body = await grafana("/api/prometheus/grafana/api/v1/alerts");
    return (body.data?.alerts ?? []).filter(a => /^(alerting|firing)/i.test(a.state ?? ""));
}

async function check() {
    const now = Math.floor(Date.now() / 1000);
    const window = `${Math.max(1, now - liveSince + LIVE_SKEW_S)}s`;
    const from = deploySince - DEPLOY_SKEW_S;
    const [requests, errors, warm, p95, starts, firstRequest, alerts] = await Promise.all([
        loki(`sum(count_over_time(${REAL} [${window}]))`, now),
        loki(`sum(count_over_time(${REAL} | StatusCode=~"5.." [${window}]))`, now),
        loki(`sum(count_over_time(${REAL}${WARM} [${window}]))`, now),
        loki(`quantile_over_time(0.95, ${REAL}${WARM} | unwrap Duration [${window}]) by (service_name)`, now),
        lines(STARTED, from, now + 1, 1000),
        lines(ANY_REQUEST, from, now + 1, 1).then(ts => ts[0]),
        firingAlerts(),
    ]);

    const serving = firstRequest === undefined ? 0 : starts.filter(t => t > firstRequest).length;
    const restarts = serving + Math.max(0, starts.length - serving - 1);
    const failures = [];
    const rate = requests ? errors / requests : 0;
    if (requests >= gates.min_requests && rate > gates.max_error_rate) {
        failures.push(`5xx rate ${(rate * 100).toFixed(1)} % (${errors} of ${requests}) is above ${gates.max_error_rate * 100} %`);
    }
    if (warm >= gates.min_requests && p95 > gates.max_p95_ms) {
        failures.push(`p95 of warm requests ${Math.round(p95)} ms is above ${gates.max_p95_ms} ms`);
    }
    if (restarts > gates.max_restarts) failures.push(`the API restarted ${restarts} time(s) after the deploy started it`);
    for (const a of alerts) {
        const name = a.labels?.alertname ?? "(unnamed)";
        if (a.labels?.severity === gates.fail_on_severity && !ignored.has(name)) failures.push(`alert firing: ${name}`);
    }
    const p95Text = warm >= gates.min_requests ? `${Math.round(p95)} ms` : `n/a (${warm} warm)`;
    return { failures, line: `requests ${requests}, 5xx ${errors}, p95 ${p95Text}, restarts ${restarts}, critical alerts ${alerts.filter(a => a.labels?.severity === gates.fail_on_severity).length}` };
}

function summary(lines) {
    if (GITHUB_STEP_SUMMARY) appendFileSync(GITHUB_STEP_SUMMARY, lines.join("\n") + "\n");
}

const deadline = Date.now() + bakeMinutes * 60_000;
let errorsInARow = 0;
let last = "";
console.log(`Baking for ${bakeMinutes} min, checking every ${gates.interval_seconds} s`);
for (;;) {
    try {
        const { failures, line } = await check();
        errorsInARow = 0;
        last = line;
        console.log(`${new Date().toISOString()}  ${line}`);
        if (failures.length) {
            for (const f of failures) console.log(GITHUB_ACTIONS ? `::error title=Bake failed::${f}` : `FAILED: ${f}`);
            summary([`## ❌ Bake failed`, "", ...failures.map(f => `- ${f}`), "", `Last check: ${line}`, ""]);
            process.exit(1);
        }
    } catch (err) {
        // Without numbers nothing can be judged; promoting an unwatched release would make it the rollback target.
        console.log(`Check failed: ${err.message}`);
        if (++errorsInARow >= 3) {
            summary(["## ❌ Bake failed", "", `- Grafana did not answer three checks in a row: ${err.message}`, ""]);
            process.exit(1);
        }
    }
    if (Date.now() >= deadline && !errorsInARow) break;
    // Past the deadline only after a failed check: retry at the normal pace.
    const left = deadline - Date.now();
    await sleep(left > 0 ? Math.min(gates.interval_seconds * 1000, left) : gates.interval_seconds * 1000);
}
summary([`Bake passed (${bakeMinutes} min): ${last}`, ""]);
console.log("Bake passed");
