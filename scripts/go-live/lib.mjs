// Shared helpers for the go-live kit: the two env files, logging, HTTP and shell calls.
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { spawnSync } from "node:child_process";
import { randomBytes } from "node:crypto";
import { fileURLToPath } from "node:url";
import path from "node:path";

export const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../..");
export const KIT_ENV = path.join(ROOT, "notes/go-live.env");
export const PROD_ENV = path.join(ROOT, "notes/production.env");
export const MARKER = "# ---- paste from here ----";

export const step = s => console.log(`\n\x1b[1m== ${s}\x1b[0m`);
export const log = s => console.log(`   ${s}`);
export const ok = s => console.log(`   \x1b[32m✓\x1b[0m ${s}`);
export const warn = s => console.log(`   \x1b[33m!\x1b[0m ${s}`);
// Throws; go-live.mjs prints it. process.exit() right after a fetch crashes Node 24 on Windows and can lose the message.
export const fail = s => { throw new Error(s); };

// A KEY=VALUE file that keeps its comments and order when a value changes.
export class EnvFile {
    constructor(file) {
        this.file = file;
        this.lines = existsSync(file) ? readFileSync(file, "utf8").split(/\r?\n/) : [];
    }
    #index(key) { return this.lines.findIndex(l => l.startsWith(`${key}=`)); }
    has(key) { return this.#index(key) >= 0; }
    get(key) {
        const i = this.#index(key);
        return i < 0 ? "" : this.lines[i].slice(key.length + 1).trim();
    }
    // Empty, TODO or a <placeholder> counts as unset.
    isSet(key) { const v = this.get(key); return v !== "" && v !== "TODO" && !/^<.*>$/.test(v); }
    need(key) { if (!this.isSet(key)) fail(`${key} is not set in ${path.relative(ROOT, this.file)}`); return this.get(key); }
    set(key, value) {
        const i = this.#index(key);
        if (i >= 0) this.lines[i] = `${key}=${value}`;
        else {
            while (this.lines.length && this.lines.at(-1) === "") this.lines.pop();
            this.lines.push(`${key}=${value}`, "");
        }
        writeFileSync(this.file, this.lines.join("\n"), { mode: 0o600 });
    }
    // The KEY=VALUE pairs below the paste marker (production.env) or all of them.
    entries() {
        const start = this.lines.indexOf(MARKER) + 1;
        return this.lines.slice(start)
            .filter(l => /^[A-Z0-9_]+=/.test(l))
            .map(l => { const i = l.indexOf("="); return [l.slice(0, i), l.slice(i + 1).trim()]; });
    }
}

export const kitEnv = () => {
    if (!existsSync(KIT_ENV)) fail("notes/go-live.env is missing. Run: node scripts/go-live/go-live.mjs init");
    return new EnvFile(KIT_ENV);
};
export const prodEnv = () => {
    if (!existsSync(PROD_ENV)) createProdEnv(kitEnv());
    return new EnvFile(PROD_ENV);
};

const secret = () => randomBytes(32).toString("base64url");

/**
 * Writes notes/production.env once, on first use: the generated secrets, everything that follows from DOMAIN and
 * OVH_REGION, and TODO where a later command ('vps', 'storage', 'email') or you fill in the value. 'dokploy' refuses
 * to run while a TODO is left. Never overwritten: the secrets in it can't be regenerated once Postgres or the
 * backups use them.
 */
function createProdEnv(kit) {
    const domain = kit.need("DOMAIN");
    const region = (kit.get("OVH_REGION") || "GRA").toLowerCase();
    const s3 = `s3.${region}.io.cloud.ovh.net`;
    const lines = [
        "# Production environment for Dokploy, written by the go-live kit. Gitignored. Secrets: keep a copy in your password",
        "# manager, BACKUP_CIPHER_PASS above all (no backup can be read without it). TODO: filled by 'vps', 'storage' and",
        "# 'email', or by you (ALERT_EMAIL). Empty: the feature is off, or CD sets it (*_IMAGE).",
        MARKER,
        ...["API_IMAGE", "MIGRATIONS_IMAGE", "WEB_IMAGE", "KEYCLOAK_IMAGE", "SITE_IMAGE", "POSTGRES_IMAGE", "BACKUP_AGENT_IMAGE"].map(k => `${k}=`),
        "API_PORT=8080",
        `POSTGRES_PASSWORD=${secret()}`,
        `KEYCLOAK_PASSWORD=${secret()}`,
        `KEYCLOAK_DB_PASSWORD=${secret()}`,
        `GRAFANA_ADMIN_PASSWORD=${secret()}`,
        `BACKUP_CIPHER_PASS=${secret()}`,
        `SITE_PUBLIC_URL=https://${domain}`,
        `API_PUBLIC_URL=https://app.${domain}`,
        `KEYCLOAK_PUBLIC_URL=https://auth.${domain}`,
        `GRAFANA_PUBLIC_URL=https://grafana.${domain}`,
        `KEYCLOAK_SMTP_FROM=no-reply@${domain}`,
        `GRAFANA_SMTP_FROM=alerts@${domain}`,
        `EMAIL_FROM=Kupro <no-reply@${domain}>`,
        `EMAIL_REPLY_TO=contact@${domain}`,
        `ALERT_EMAIL=${kit.isSet("KC_ADMIN_EMAIL") ? kit.get("KC_ADMIN_EMAIL") : "TODO"}`,
        "MEMBERS_GUESTS_PER_SEAT=5",
        "MEMBERS_AGENTS_PER_SEAT=1",
        "BETA_INVITE_ONLY=true",
        `BETA_OPERATOR_EMAIL=contact@${domain}`,
        `STORAGE_URL=https://${s3}`,
        `STORAGE_REGION=${region}`,
        "STORAGE_BUCKET=kupro-attachments",
        "STORAGE_ACCESS_KEY=TODO",
        "STORAGE_SECRET_KEY=TODO",
        "KEYS_BUCKET=kupro-keys",
        "KEYS_ACCESS_KEY=TODO",
        "KEYS_SECRET_KEY=TODO",
        `BACKUP_S3_ENDPOINT=${s3}`,
        `BACKUP_S3_REGION=${region}`,
        "BACKUP_S3_BUCKET=kupro-pgbackrest",
        "BACKUP_S3_KEY=TODO",
        "BACKUP_S3_KEY_SECRET=TODO",
        `BACKUP_OPS_URL=https://${s3}`,
        "BACKUP_OPS_BUCKET=kupro-backup-ops",
        "BACKUP_OPS_ACCESS_KEY=TODO",
        "BACKUP_OPS_SECRET_KEY=TODO",
        "BACKUP_CONSOLE_SSH=TODO",
        "SMTP_USER=TODO",
        "SMTP_PASSWORD=TODO",
        "SCALEWAY_AI_KEY=TODO",
        "TRELLO_API_KEY=",
        ...["ELMAHIO_API_KEY", "ELMAHIO_LOG_ID", "ELMAHIO_HEARTBEAT_WAL", "ELMAHIO_HEARTBEAT_BACKUP", "ELMAHIO_HEARTBEAT_VERIFY", "ELMAHIO_HEARTBEAT_DRILL"].map(k => `${k}=`),
        "",
    ];
    writeFileSync(PROD_ENV, lines.join("\n"), { mode: 0o600 });
    ok(`created notes/production.env for ${domain}, with generated secrets`);
    warn("Copy notes/production.env into your password manager now: BACKUP_CIPHER_PASS can never be recovered.");
}

export async function http(method, url, { headers = {}, body, form, allow = [] } = {}) {
    const init = { method, headers: { ...headers } };
    if (form) {
        init.body = new URLSearchParams(form);
    } else if (body !== undefined) {
        init.body = typeof body === "string" ? body : JSON.stringify(body);
        init.headers["Content-Type"] ??= "application/json";
    }
    const res = await fetch(url, init);
    const text = await res.text();
    if (!res.ok && !allow.includes(res.status)) {
        throw new Error(`${method} ${url.replace(/\?.*/, "")} → ${res.status} ${text.slice(0, 500)}`);
    }
    let data = text;
    try { data = text ? JSON.parse(text) : null; } catch { /* not JSON */ }
    return { status: res.status, data };
}

// Runs a program with the terminal attached (ssh prompts work). Returns the exit code.
export function run(cmd, args, { input } = {}) {
    const r = spawnSync(cmd, args, { stdio: input === undefined ? "inherit" : ["pipe", "inherit", "inherit"], input, shell: false });
    if (r.error) fail(`${cmd}: ${r.error.message}`);
    return r.status;
}

export function capture(cmd, args, { input } = {}) {
    const r = spawnSync(cmd, args, { encoding: "utf8", input });
    if (r.error) fail(`${cmd}: ${r.error.message}`);
    return { code: r.status, out: (r.stdout || "").trim(), err: (r.stderr || "").trim() };
}

export const sleep = ms => new Promise(r => setTimeout(r, ms));
