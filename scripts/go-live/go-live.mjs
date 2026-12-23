#!/usr/bin/env node
// Go-live kit: scripts the production setup in docs/runbooks/deploy.md. Every command is safe to rerun.
// Reads credentials from notes/go-live.env and fills notes/production.env (both gitignored).
// Order: init → vps → storage → email → dns → dokploy → github → (first deploy) → keycloak → cd → check.
import { existsSync, writeFileSync } from "node:fs";
import { Resolver } from "node:dns/promises";
import { randomBytes } from "node:crypto";
import path from "node:path";
import { ROOT, KIT_ENV, kitEnv, prodEnv, http, run, capture, step, log, ok, warn, fail } from "./lib.mjs";
import { storage, tokenUrl } from "./ovh.mjs";
import { email, emailRecords } from "./scaleway.mjs";
import { dokploy } from "./dokploy.mjs";
import { sendTestAlert } from "../grafana-test-alert.mjs";

const HELP = `Usage: node scripts/go-live/go-live.mjs <command>

  init        Create notes/go-live.env and say where each credential comes from
  vps         Harden the VPS, install Dokploy, create the data volumes (over SSH)
  storage     OVHcloud: 5 buckets, one S3 user each, CORS; keys into production.env
  email       Scaleway: TEM domain + SMTP key, Generative APIs key; into production.env
  dns         The records to add at your DNS host, and which ones already resolve
  dokploy     Panel domain, compose app, environment, domains (needs DOKPLOY_URL + DOKPLOY_API_KEY)
  github      production environment (main only) + Dokploy and CD bot secrets, CLI download secrets, the URL variables, auto-merge
  keycloak    Create your permanent Keycloak admin (2FA on first sign-in), and give the operator role to
              OPERATOR_EMAILS once they have signed up in the app
              --delete-bootstrap  then delete the bootstrap admin, once yours has 2FA and the operators have the role
              Also creates CD's smoke user (smoke@<DOMAIN>) and stores its secrets in GitHub
  cd          After the first deploy, CD's bake and alert (ADR-023): a Grafana service account token and GRAFANA_URL
  check       What is still TODO, DNS, HTTPS endpoints; --test-email sends Grafana's test alert`;

const TEMPLATE = `# Credentials for scripts/go-live. Gitignored. Move the keys to your password manager after go-live, then delete this file.
DOMAIN=kupro.dk
VPS_IP=TODO
# The SSH login, e.g. ubuntu@1.2.3.4. Log in with your key once before 'vps'.
VPS_SSH=TODO

# OVHcloud API token: open the URL 'init' prints, sign in, validity Unlimited (or a few days).
OVH_APPLICATION_KEY=TODO
OVH_APPLICATION_SECRET=TODO
OVH_CONSUMER_KEY=TODO
# Public Cloud → your project → the id under its name (Object Storage lives in a Public Cloud project).
OVH_PROJECT_ID=TODO
OVH_REGION=GRA

# Scaleway: console → IAM → API keys → Generate, for yourself, default project = the one for Kupro.
SCW_ACCESS_KEY=TODO
SCW_SECRET_KEY=TODO

# Dokploy: after 'vps', tunnel (ssh -L 3000:127.0.0.1:3000 <VPS_SSH>), open http://localhost:3000, create the admin,
# then Settings → Profile → API keys. Plain http only through the tunnel; https://<DOKPLOY_PANEL_HOST> once it loads.
DOKPLOY_URL=TODO
DOKPLOY_API_KEY=TODO
DOKPLOY_PANEL_HOST=deploy.kupro.dk
LETSENCRYPT_EMAIL=TODO

# The mailbox for contact@<DOMAIN> and its alias support@, which the app's emails reply to: 'ovh' (OVHcloud Zimbra
# Starter; create the account and alias in its control panel) adds its MX records and SPF include to 'dns'. Empty: no mailbox records.
MAILBOX=ovh

# Your permanent Keycloak admin (master realm).
KC_ADMIN_USER=TODO
KC_ADMIN_EMAIL=TODO
# Kupro's staff, comma-separated: sign up in the app with these, then 'keycloak' gives them the operator role (task 040).
# Empty: KC_ADMIN_EMAIL.
OPERATOR_EMAILS=

# CD (ADR-023): a fine-grained GitHub token for this repository only, with Variables, Contents, Pull requests, Issues
# and Workflows: read and write (a revert can touch .github/workflows). It promotes LAST_GOOD_TAG and opens revert PRs
# that run CI. 'github' stores it, so the first deploy can promote.
DEPLOY_BOT_TOKEN=TODO

# Written by the kit:
KUPRO_SMOKE_PASSWORD=
DOKPLOY_COMPOSE_ID=
SCW_TEM_DOMAIN_ID=
CLI_STORAGE_ACCESS_KEY=
CLI_STORAGE_SECRET_KEY=
`;

function init() {
    if (existsSync(KIT_ENV)) ok("notes/go-live.env exists");
    else { writeFileSync(KIT_ENV, TEMPLATE, { mode: 0o600 }); ok("created notes/go-live.env"); }
    log("Fill in the TODOs in notes/go-live.env. 'vps' then writes notes/production.env with generated secrets. Where the values come from:");
    log(`  OVH token (pre-filled rights): ${tokenUrl()}`);
    log("  Scaleway key: https://console.scaleway.com/iam/api-keys");
    log("Then run: vps, storage, email, dns, dokploy, github.");
}

function vps() {
    const kit = kitEnv(), prod = prodEnv();
    const target = kit.need("VPS_SSH");
    step(`VPS ${target}`);
    const files = ["harden.sh", "dokploy.sh"].map(f => path.join(ROOT, "infrastructure/vps", f));
    if (run("scp", [...files, `${target}:`]) !== 0) fail("scp failed");
    // harden.sh turns password login off once it sees this key login.
    if (run("ssh", ["-t", target, "sudo bash harden.sh && sudo bash dokploy.sh"]) !== 0) fail("VPS setup failed; fix and rerun 'vps'");
    prod.set("BACKUP_CONSOLE_SSH", `ssh -L 9090:127.0.0.1:9090 ${target}`);
    ok("BACKUP_CONSOLE_SSH set");
    log(`Next, within minutes (the first visitor gets the admin account): ssh -L 3000:127.0.0.1:3000 ${target}`);
    log("then open http://localhost:3000, create the Dokploy admin and an API key. DOKPLOY_URL=http://localhost:3000 works while the tunnel is open.");
}

async function dns() {
    const kit = kitEnv();
    const domain = kit.need("DOMAIN"), ip = kit.need("VPS_IP");
    const records = [["@", "A", ip], ["*", "A", ip], ...mailboxRecords(kit, await emailRecords(kit))];
    step(`DNS for ${domain}`);
    log("At one.com: Advanced settings → DNS settings → DNS records → create each missing record.");
    log("Hostname '@' is the domain itself; leave the hostname empty if the form has no '@'. '*' covers app, auth, grafana, www, deploy.");
    log("An MX value is '<priority> <host>': put each in the form's priority and host fields. Keep a single SPF (v=spf1) record.");
    const r = new Resolver();
    r.setServers(["1.1.1.1", "9.9.9.9"]);
    const fqdn = n => (n === "@" ? domain : `${n}.${domain}`);
    let missing = 0;
    for (const [name, type, value] of records) {
        let found = false;
        try {
            if (type === "A" && name === "*") {
                // A name nobody uses proves the wildcard; the service names must resolve too, by wildcard or their own record.
                const hosts = [`wildcard-${randomBytes(4).toString("hex")}`, "app", "auth", "grafana", "www", kit.get("DOKPLOY_PANEL_HOST").split(".")[0] || "deploy"];
                const bad = [];
                for (const h of hosts) if (!(await r.resolve4(`${h}.${domain}`).catch(() => [])).includes(value)) bad.push(h);
                found = bad.length === 0;
                if (!found) warn(`not resolving to ${value}: ${bad.map(h => `${h}.${domain}`).join(", ")}`);
            } else if (type === "A") found = (await r.resolve4(fqdn(name))).includes(value);
            else if (type === "MX") {
                const [priority, host] = value.split(" ");
                found = (await r.resolveMx(fqdn(name))).some(m => m.exchange === host && m.priority === Number(priority));
            }
            else {
                const txt = (await r.resolveTxt(fqdn(name))).map(c => c.join(""));
                // SPF: one record holding every include (Scaleway's, and the mailbox's).
                found = value.startsWith("v=spf1")
                    ? txt.some(t => t.startsWith("v=spf1") && (value.match(/include:\S+/g) ?? [value]).every(i => t.includes(i)))
                    : txt.includes(value);
                if (!found && value.startsWith("v=spf1") && txt.some(t => t.startsWith("v=spf1"))) {
                    warn("An SPF record exists already: add the include to it instead of a second SPF record.");
                }
            }
        } catch { /* not there yet */ }
        if (!found) missing++;
        console.log(`   ${found ? "\x1b[32m✓\x1b[0m" : "\x1b[33m·\x1b[0m"} ${type.padEnd(4)} ${name.padEnd(28)} ${value}`);
    }
    if (!records.some(([, t]) => t === "TXT")) warn("Run 'email' first to see the mail records too.");
    missing ? warn(`${missing} missing. DNS changes can take up to an hour; rerun 'dns' to check.`) : ok("all records resolve");
    return missing;
}

/**
 * The mailbox's records for contact@<DOMAIN> (MAILBOX in go-live.env): its MX hosts, and its include folded into the
 * one SPF record Scaleway's sending already needs. A second SPF record would make both fail.
 */
function mailboxRecords(kit, sending) {
    if (kit.get("MAILBOX") !== "ovh") return sending;
    const include = "include:mx.ovh.com";
    const spf = sending.find(([n, t, v]) => n === "@" && t === "TXT" && v.startsWith("v=spf1"));
    const merged = spf
        ? sending.map(rec => (rec === spf && !rec[2].includes(include) ? ["@", "TXT", rec[2].replace(/\s+([~-]all)$/, ` ${include} $1`)] : rec))
        : [...sending, ["@", "TXT", `v=spf1 ${include} -all`]];
    return [...merged, ["@", "MX", "1 mx1.mail.ovh.net"], ["@", "MX", "5 mx2.mail.ovh.net"], ["@", "MX", "100 mx3.mail.ovh.net"]];
}

function github() {
    const kit = kitEnv(), prod = prodEnv();
    const repo = capture("gh", ["repo", "view", "--json", "nameWithOwner", "-q", ".nameWithOwner"]).out || fail("gh is not signed in");
    const url = kit.need("DOKPLOY_URL");
    if (!url.startsWith("https://")) fail("DOKPLOY_URL must be https (the panel domain), or the API key crosses the internet in clear text");
    step(`GitHub ${repo}`);
    const api = (method, p, body) => capture("gh", ["api", "-X", method, `repos/${repo}/${p}`, ...(body ? ["--input", "-"] : [])], { input: body && JSON.stringify(body) });
    const env = api("PUT", "environments/production", { deployment_branch_policy: { protected_branches: false, custom_branch_policies: true } });
    if (env.code !== 0) fail(env.err);
    // Exactly one policy: branch main. Anything else would let other refs deploy.
    const must = r => (r.code === 0 ? r : fail(`gh api: ${r.err}`));
    const list = must(api("GET", "environments/production/deployment-branch-policies"));
    const policies = JSON.parse(list.out || "{}").branch_policies ?? [];
    for (const p of policies.filter(p => !(p.name === "main" && p.type === "branch"))) {
        must(api("DELETE", `environments/production/deployment-branch-policies/${p.id}`));
        log(`removed deployment policy ${p.type} ${p.name}`);
    }
    if (!policies.some(p => p.name === "main" && p.type === "branch")) {
        must(api("POST", "environments/production/deployment-branch-policies", { name: "main", type: "branch" }));
    }
    ok("environment production, deploys from main only");
    const secret = (name, value, scope) => {
        if (capture("gh", ["secret", "set", name, "--repo", repo, ...scope], { input: value }).code !== 0) fail(`gh secret set ${name}`);
        ok(`secret ${name}${scope.length ? " (production)" : ""}`);
    };
    for (const k of ["DOKPLOY_URL", "DOKPLOY_API_KEY", "DOKPLOY_COMPOSE_ID"]) secret(k, kit.need(k).replace(/\/$/, ""), ["--env", "production"]);
    if (kit.isSet("CLI_STORAGE_ACCESS_KEY")) for (const k of ["CLI_STORAGE_ACCESS_KEY", "CLI_STORAGE_SECRET_KEY"]) secret(k, kit.get(k), []);
    // CD promotes LAST_GOOD_TAG with it, from the first deploy on (ADR-023).
    if (kit.isSet("DEPLOY_BOT_TOKEN")) secret("DEPLOY_BOT_TOKEN", kit.get("DEPLOY_BOT_TOKEN"), ["--env", "production"]);
    else warn("DEPLOY_BOT_TOKEN is not set: CD will deploy but fail at Promote. Fill it in and rerun 'github'.");
    // The images are built with these (runbook: GitHub configuration).
    for (const [name, key] of [["KEYCLOAK_PUBLIC_URL", "KEYCLOAK_PUBLIC_URL"], ["SITE_URL", "SITE_PUBLIC_URL"], ["APP_URL", "API_PUBLIC_URL"]]) {
        must(capture("gh", ["variable", "set", name, "--repo", repo, "--body", prod.need(key)]));
        ok(`variable ${name}=${prod.get(key)}`);
    }
    // The merge gate (ADR-023 §1): the ruleset requires CI result on an up-to-date branch; auto-merge (squash) lands it.
    must(capture("gh", ["api", "-X", "PATCH", `repos/${repo}`, "-F", "allow_auto_merge=true", "-F", "allow_update_branch=true"]));
    ok("auto-merge and 'Update branch' on");
    log("First deploy: gh variable set DEPLOY_ENABLED --body true, then push to main. Or run cd.yml by hand.");
}

async function keycloak(deleteBootstrap) {
    const kit = kitEnv(), prod = prodEnv();
    const base = prod.need("KEYCLOAK_PUBLIC_URL");
    const token = (await http("POST", `${base}/realms/master/protocol/openid-connect/token`, {
        form: { grant_type: "password", client_id: "admin-cli", username: "admin", password: prod.need("KEYCLOAK_PASSWORD") },
        allow: [401],
    }));
    // A 401 can't tell a wrong password from a deleted account, so it is never reported as success.
    if (token.status === 401) {
        fail("admin / KEYCLOAK_PASSWORD does not sign in. Either the bootstrap admin is deleted already (then you are done), or the password in production.env is wrong.");
    }
    const headers = { Authorization: `Bearer ${token.data.access_token}` };
    const kc = async (method, p, body, allow) => (await http(method, `${base}/admin/realms/master${p}`, { headers, body, allow })).data;
    const operatorsReady = await operators(base, headers, kit, prod);
    await smokeUser(base, headers, kit);
    const username = kit.need("KC_ADMIN_USER");
    if (username.toLowerCase() === "admin") fail("KC_ADMIN_USER must not be 'admin': that is the bootstrap account this replaces");
    const find = async () => (await kc("GET", `/users?exact=true&username=${encodeURIComponent(username)}`))[0];
    const isAdmin = async id => (await kc("GET", `/users/${id}/role-mappings/realm`)).some(r => r.name === "admin");

    step(`Keycloak admin ${username}`);
    let user = await find();
    if (deleteBootstrap) {
        if (!user) fail(`${username} does not exist; run 'keycloak' first`);
        if (!(await isAdmin(user.id))) fail(`${username} lacks the admin role; run 'keycloak' first`);
        const creds = await kc("GET", `/users/${user.id}/credentials`);
        if (!creds.some(c => c.type === "otp") || user.requiredActions?.length) {
            fail(`${username} has not finished setting up 2FA and a password. Sign in at ${base}/admin first.`);
        }
        // After this, roles are given in the admin console only: finish the operators while the kit still can.
        if (!operatorsReady) fail("Not every OPERATOR_EMAILS account has the operator role yet; see above.");
        const bootstrap = (await kc("GET", "/users?exact=true&username=admin"))[0];
        if (bootstrap && bootstrap.id !== user.id) await kc("DELETE", `/users/${bootstrap.id}`);
        return ok("bootstrap admin deleted. KEYCLOAK_PASSWORD no longer signs in anywhere.");
    }
    if (!user) {
        await kc("POST", "/users", {
            username, email: kit.need("KC_ADMIN_EMAIL"), emailVerified: true, enabled: true,
            requiredActions: ["CONFIGURE_TOTP", "UPDATE_PASSWORD"],
        });
        user = await find();
        log("user created");
    }
    // Resumes a run that stopped halfway: the role is added again (a no-op if present).
    if (!(await isAdmin(user.id))) await kc("POST", `/users/${user.id}/role-mappings/realm`, [await kc("GET", "/roles/admin")]);
    ok("has the admin role");
    // A user who finished setup keeps their password; one who hasn't gets a fresh one-time password.
    if (!user.requiredActions?.length) return ok(`set up already. Run: keycloak --delete-bootstrap`);
    const temp = randomBytes(12).toString("base64url");
    await kc("PUT", `/users/${user.id}/reset-password`, { type: "password", value: temp, temporary: true });
    ok(`one-time password: ${temp}`);
    log(`Sign in at ${base}/admin: set a password and scan the 2FA code. Then run: keycloak --delete-bootstrap`);
}

/**
 * Gives the kupro-operator realm role (task 040) to every OPERATOR_EMAILS account (default: KC_ADMIN_EMAIL) in realm
 * kupro. Accounts exist once the person has signed up in the app. True when all of them have it.
 */
async function operators(base, headers, kit, prod) {
    const emails = (kit.isSet("OPERATOR_EMAILS") ? kit.get("OPERATOR_EMAILS") : kit.need("KC_ADMIN_EMAIL")).split(",").map(e => e.trim().toLowerCase()).filter(Boolean);
    const kc = async (method, p, body, allow) => (await http(method, `${base}/admin/realms/kupro${p}`, { headers, body, allow })).data;
    step(`Operators: ${emails.join(", ")}`);
    // The realm file has the role; a realm imported before it existed doesn't (runbook: Realm drift).
    let role = await kc("GET", "/roles/kupro-operator", undefined, [404]);
    if (!role?.name) {
        await kc("POST", "/roles", { name: "kupro-operator", description: "Kupro's own staff: the operator backoffice (task 040). Given by hand, never to customers." });
        role = await kc("GET", "/roles/kupro-operator");
        log("role kupro-operator created");
    }
    let ready = true;
    for (const email of emails) {
        const user = (await kc("GET", `/users?exact=true&email=${encodeURIComponent(email)}`))[0];
        if (!user) {
            ready = false;
            warn(`${email} hasn't signed up yet: sign up at ${prod.need("API_PUBLIC_URL")}, then run 'keycloak' again`);
            continue;
        }
        const roles = await kc("GET", `/users/${user.id}/role-mappings/realm`);
        if (!roles.some(r => r.name === "kupro-operator")) await kc("POST", `/users/${user.id}/role-mappings/realm`, [role]);
        ok(`${email} is an operator (sign out and in again to see /operator)`);
    }
    return ready;
}

// GitHub secrets on the production environment, where cd.yml reads them.
function prodSecret(repo, name, value) {
    if (capture("gh", ["secret", "set", name, "--repo", repo, "--env", "production"], { input: value }).code !== 0) fail(`gh secret set ${name}`);
    ok(`secret ${name} (production)`);
}
const ghRepo = () => capture("gh", ["repo", "view", "--json", "nameWithOwner", "-q", ".nameWithOwner"]).out || fail("gh is not signed in");

/**
 * CD's smoke user (ADR-023 §4) in realm kupro: smoke@<DOMAIN>, no 2FA, its password only in go-live.env and GitHub.
 * Its workspace is made by hand once (runbook: CD smoke user), since creating one needs a beta invite.
 */
async function smokeUser(base, headers, kit) {
    const email = `smoke@${kit.need("DOMAIN")}`;
    const kc = async (method, p, body, allow) => (await http(method, `${base}/admin/realms/kupro${p}`, { headers, body, allow })).data;
    step(`CD smoke user ${email}`);
    let user = (await kc("GET", `/users?exact=true&email=${encodeURIComponent(email)}`))[0];
    const created = !user;
    if (created) {
        await kc("POST", "/users", { username: email, email, firstName: "Kupro", lastName: "Smoke", emailVerified: true, enabled: true });
        user = (await kc("GET", `/users?exact=true&email=${encodeURIComponent(email)}`))[0];
        log("user created");
    }
    // A rerun keeps the password, unless go-live.env lost it or the user is new (e.g. a realm restored from before).
    // Saved only once Keycloak took it, so a failed reset can't leave a password that a rerun would publish unapplied.
    const fresh = !kit.isSet("KUPRO_SMOKE_PASSWORD");
    if (created || fresh) {
        const smokePassword = fresh ? randomBytes(24).toString("base64url") : kit.get("KUPRO_SMOKE_PASSWORD");
        await kc("PUT", `/users/${user.id}/reset-password`, { type: "password", value: smokePassword, temporary: false });
        if (fresh) kit.set("KUPRO_SMOKE_PASSWORD", smokePassword);
        ok("password set (KUPRO_SMOKE_PASSWORD in go-live.env)");
    }
    const repo = ghRepo();
    prodSecret(repo, "KUPRO_SMOKE_USER", email);
    prodSecret(repo, "KUPRO_SMOKE_PASSWORD", kit.get("KUPRO_SMOKE_PASSWORD"));
    log(`Once: sign in as ${email} in a private window, open a beta invite link (operator backoffice: invite your own`);
    log("address, copy the link from the email) and create the workspace 'Kupro smoke'. The smoke tests need it.");
}

/** CD's Grafana access (ADR-023): the bake and the rollback alert. Also stores DEPLOY_BOT_TOKEN again. Rerun to rotate. */
async function cd() {
    const kit = kitEnv(), prod = prodEnv();
    const repo = ghRepo();
    const g = prod.need("GRAFANA_PUBLIC_URL");
    const auth = { Authorization: `Basic ${Buffer.from(`admin:${kit.get("GRAFANA_PASSWORD") || prod.need("GRAFANA_ADMIN_PASSWORD")}`).toString("base64")}` };
    step(`Grafana service account kupro-cd (${g})`);
    // Admin: the rollback alert reads the provisioned contact point (scripts/deploy-alert.mjs). Its token sits next to
    // DOKPLOY_API_KEY, which controls far more.
    let account = (await http("GET", `${g}/api/serviceaccounts/search?query=kupro-cd`, { headers: auth })).data.serviceAccounts?.find(a => a.name === "kupro-cd");
    if (!account) {
        account = (await http("POST", `${g}/api/serviceaccounts`, { headers: auth, body: { name: "kupro-cd", role: "Admin" } })).data;
        log("service account created");
    }
    const token = (await http("POST", `${g}/api/serviceaccounts/${account.id}/tokens`, {
        headers: auth, body: { name: `cd-${new Date().toISOString().replace(/[:.]/g, "-")}` },
    })).data.key;
    prodSecret(repo, "GRAFANA_DEPLOY_TOKEN", token);
    if (capture("gh", ["variable", "set", "GRAFANA_URL", "--repo", repo, "--body", g]).code !== 0) fail("gh variable set GRAFANA_URL");
    ok(`variable GRAFANA_URL=${g}`);
    log("Older cd-* tokens stay valid: delete them in Grafana → Administration → Service accounts → kupro-cd.");

    step("DEPLOY_BOT_TOKEN");
    prodSecret(repo, "DEPLOY_BOT_TOKEN", kit.need("DEPLOY_BOT_TOKEN"));
    log("CD now smoke-tests, bakes, promotes LAST_GOOD_TAG and rolls back by itself.");
}

async function check(testEmail) {
    const kit = kitEnv(), prod = prodEnv();
    step("Still to fill in");
    const todo = [...prod.entries(), ...kit.lines.filter(l => /^[A-Z0-9_]+=/.test(l)).map(l => l.split("="))]
        .filter(([, v]) => v === "TODO").map(([k]) => k);
    todo.length ? warn(todo.join(", ")) : ok("nothing");
    await dns();

    step("Endpoints");
    const site = `https://${kit.need("DOMAIN")}`;
    const targets = [
        ["site", site],
        ["app status", `${prod.need("API_PUBLIC_URL")}/api/v1/status`],
        ["Keycloak realm", `${prod.need("KEYCLOAK_PUBLIC_URL")}/realms/kupro/.well-known/openid-configuration`],
        ["Grafana", `${prod.need("GRAFANA_PUBLIC_URL")}/api/health`],
    ];
    if (kit.get("DOKPLOY_URL").startsWith("https://")) targets.push(["Dokploy panel", kit.get("DOKPLOY_URL")]);
    for (const [name, url] of targets) {
        try {
            const r = await http("GET", url, { allow: [301, 302, 401, 403, 404, 500, 502, 503, 504] });
            const good = r.status < 400 || (name === "Dokploy panel" && r.status < 500);
            const extra = name === "app status" && good ? ` ${r.data?.version ?? ""}` : "";
            good ? ok(`${name} ${r.status}${extra}`) : warn(`${name} ${r.status} ${url}`);
        } catch (e) { warn(`${name}: ${e.cause?.code ?? e.message} ${url}`); }
    }

    if (testEmail) {
        step("Grafana test alert");
        const g = prod.need("GRAFANA_PUBLIC_URL");
        const auth = { Authorization: `Basic ${Buffer.from(`admin:${kit.get("GRAFANA_PASSWORD") || prod.need("GRAFANA_ADMIN_PASSWORD")}`).toString("base64")}` };
        await sendTestAlert(g, auth, "kupro-email", {
            labels: { alertname: "Kupro test alert", severity: "warning" },
            annotations: { summary: "Sent by the go-live kit's check --test-email. Nothing is wrong." },
        });
        ok(`sent to ${prod.get("ALERT_EMAIL")}; check the inbox`);
    }
    log("Still by hand: the Healthchecks.io checks (runbook Backups step 3), PingPuffin check, the smoke test (runbook steps 8–10).");
}

const [cmd, ...args] = process.argv.slice(2);
const commands = {
    init,
    vps,
    storage: () => storage(kitEnv(), prodEnv()),
    email: () => email(kitEnv(), prodEnv()),
    dns,
    dokploy: () => dokploy(kitEnv(), prodEnv()),
    github,
    keycloak: () => keycloak(args.includes("--delete-bootstrap")),
    cd,
    check: () => check(args.includes("--test-email")),
};
if (!commands[cmd]) { console.log(HELP); process.exit(cmd ? 1 : 0); }
try { await commands[cmd](); } catch (e) {
    console.error(`\x1b[31mERROR: ${e.message}${e.cause?.code ? ` (${e.cause.code})` : ''}\x1b[0m`);
    process.exitCode = 1;
}
