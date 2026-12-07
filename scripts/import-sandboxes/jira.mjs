#!/usr/bin/env node
// Seeds a Jira Cloud sandbox for the recorded fixtures and live run of tasks 024 and 034 (tasks/manual-steps.md,
// Import sandboxes): two projects, KCM (company-managed Scrum) and KTM (team-managed Scrum), made if missing.
// Credentials: JIRA_SITE, JIRA_EMAIL, JIRA_TOKEN in the environment or notes/jira-sandbox.env (gitignored).
//
//   node scripts/import-sandboxes/jira.mjs [--reset]
import { existsSync, readFileSync } from 'node:fs';

const envFile = new URL('../../notes/jira-sandbox.env', import.meta.url);
if (existsSync(envFile)) {
  for (const line of readFileSync(envFile, 'utf8').split(/\r?\n/)) {
    const m = /^([A-Z_]+)=(.*)$/.exec(line);
    if (m && !process.env[m[1]]) process.env[m[1]] = m[2];
  }
}
const { JIRA_EMAIL: email, JIRA_TOKEN: token } = process.env;
const site = process.env.JIRA_SITE?.replace(/\/+$/, '');
if (!site || !email || !token) throw new Error('Set JIRA_SITE, JIRA_EMAIL and JIRA_TOKEN (or notes/jira-sandbox.env).');
const auth = `Basic ${Buffer.from(`${email}:${token}`).toString('base64')}`;

async function api(method, path, body, headers = {}) {
  const isForm = body instanceof FormData;
  const res = await fetch(`${site}/${path}`, {
    method,
    headers: { Authorization: auth, Accept: 'application/json', ...(body && !isForm ? { 'Content-Type': 'application/json' } : {}), ...headers },
    body: body ? (isForm ? body : JSON.stringify(body)) : undefined,
  });
  const text = await res.text();
  if (!res.ok) throw new Error(`${method} ${path}: ${res.status} ${text}`);
  return text ? JSON.parse(text) : null;
}
const get = (p) => api('GET', p);
const post = (p, b, h) => api('POST', p, b, h);
const put = (p, b) => api('PUT', p, b);

// ADF helpers.
const text = (t, marks) => ({ type: 'text', text: t, ...(marks ? { marks } : {}) });
const p = (...content) => ({ type: 'paragraph', content });
const doc = (...content) => ({ type: 'doc', version: 1, content });
const li = (...content) => ({ type: 'listItem', content: [p(...content)] });

const me = await get('rest/api/3/myself');
const mention = { type: 'mention', attrs: { id: me.accountId, text: `@${me.displayName}` } };

// The two projects; --reset deletes them for good first, so keys start at 1 again.
const projects = [
  { key: 'KCM', name: 'Kupro Company Managed', template: 'com.pyxis.greenhopper.jira:gh-simplified-scrum-classic' },
  { key: 'KTM', name: 'Kupro Team Managed', template: 'com.pyxis.greenhopper.jira:gh-simplified-agility-scrum' },
];
const exists = async (key) => (await fetch(`${site}/rest/api/3/project/${key}`, { headers: { Authorization: auth } })).ok;
for (const { key, name, template } of projects) {
  if (process.argv.includes('--reset') && (await exists(key))) {
    // Only a project this script made: a real site could have its own KCM.
    const found = await get(`rest/api/3/project/${key}`);
    if (found.name !== name) throw new Error(`${key} is "${found.name}", not "${name}": not deleting it.`);
    await api('DELETE', `rest/api/3/project/${key}?enableUndo=false`);
    console.log(`Deleted ${key}.`);
  }
  if (!(await exists(key))) {
    await post('rest/api/3/project', { key, name, projectTypeKey: 'software', projectTemplateKey: template, leadAccountId: me.accountId, assigneeType: 'UNASSIGNED' });
    console.log(`Created ${key}.`);
  }
}

for (const key of ['KCM', 'KTM']) {
  const found = await post('rest/api/3/search/jql', { jql: `project = ${key}`, maxResults: 1, fields: ['summary'] });
  if (found.issues.length) throw new Error(`${key} already has issues: seed only empty projects.`);
}

async function create(project, type, summary, fields = {}) {
  const r = await post('rest/api/3/issue', { fields: { project: { key: project }, issuetype: { name: type }, summary, ...fields } });
  console.log(r.key, type, summary);
  return r.key;
}
async function move(key, status, fields) {
  const { transitions } = await get(`rest/api/3/issue/${key}/transitions`);
  const t = transitions.find((x) => x.to.name === status);
  if (!t) throw new Error(`${key}: no transition to ${status}`);
  await post(`rest/api/3/issue/${key}/transitions`, { transition: { id: t.id }, ...(fields ? { fields } : {}) });
}
const comment = (key, body) => post(`rest/api/3/issue/${key}/comment`, { body });
const link = (type, inward, outward) => post('rest/api/3/issueLink', { type: { name: type }, inwardIssue: { key: inward }, outwardIssue: { key: outward } });
const browse = (key) => `${site}/browse/${key}`;

// ---- KCM: company-managed ----
const kcm = await get('rest/api/3/project/KCM');
const v10 = await post('rest/api/3/version', { projectId: kcm.id, name: '1.0', releaseDate: '2026-12-31' });
await post('rest/api/3/version', { projectId: kcm.id, name: '1.1' });
await post('rest/api/3/component', { project: 'KCM', name: 'Backend' });
await post('rest/api/3/component', { project: 'KCM', name: 'Web' });

const epic = await create('KCM', 'Epic', 'Betalinger med MobilePay', {
  description: doc(p(text('Alt om betalinger: kort, MobilePay og fakturaer. Æ, ø og å skal overleve importen.'))),
  duedate: '2027-03-31',
  customfield_10015: '2027-01-04',
});
const story = await create('KCM', 'Story', 'Checkout with MobilePay', {
  parent: { key: epic },
  labels: ['payments', 'checkout'],
  components: [{ name: 'Backend' }],
  fixVersions: [{ id: v10.id }],
  priority: { name: 'High' },
  customfield_10016: 5,
  timetracking: { originalEstimate: '4h' },
  duedate: '2027-01-29',
});
// Rich ADF: every node the converter knows, plus an unknown one (a layout) that must arrive as a fenced block.
await put(`rest/api/3/issue/${story}`, {
  fields: {
    description: doc(
      { type: 'heading', attrs: { level: 2 }, content: [text('Mål')] },
      p(text('Kunden betaler med '), text('MobilePay', [{ type: 'strong' }]), text(' i '), text('checkout', [{ type: 'em' }]), text(', se '),
        text('designet', [{ type: 'link', attrs: { href: 'https://example.com/design' } }]), text('. Ansvarlig: '), mention, text('.')),
      { type: 'bulletList', content: [li(text('Kort')), li(text('MobilePay'), text(' (nyt)', [{ type: 'strike' }]))] },
      { type: 'orderedList', content: [li(text('Vælg metode')), li(text('Bekræft'))] },
      { type: 'taskList', attrs: { localId: 'tl-1' }, content: [
        { type: 'taskItem', attrs: { localId: 'ti-1', state: 'DONE' }, content: [text('Aftale med MobilePay')] },
        { type: 'taskItem', attrs: { localId: 'ti-2', state: 'TODO' }, content: [text('Test i sandbox')] },
      ] },
      { type: 'codeBlock', attrs: { language: 'csharp' }, content: [text('var payment = await mobilePay.StartAsync(order);')] },
      { type: 'blockquote', content: [p(text('Betaling skal virke på mobil først.'))] },
      { type: 'panel', attrs: { panelType: 'warning' }, content: [p(text('Gebyrer ændres 1. februar.'))] },
      { type: 'table', content: [
        { type: 'tableRow', content: [{ type: 'tableHeader', content: [p(text('Metode'))] }, { type: 'tableHeader', content: [p(text('Gebyr'))] }] },
        { type: 'tableRow', content: [{ type: 'tableCell', content: [p(text('MobilePay'))] }, { type: 'tableCell', content: [p(text('0,75 %'))] }] },
      ] },
      { type: 'rule' },
      p(text('Status: '), { type: 'status', attrs: { text: 'I gang', color: 'blue' } }, text(' fra '), { type: 'date', attrs: { timestamp: '1767225600000' } },
        text(' '), { type: 'emoji', attrs: { shortName: ':tada:', text: '🎉' } }, { type: 'hardBreak' }, text('Kode: '), text('PAY-42', [{ type: 'code' }])),
      { type: 'expand', attrs: { title: 'Baggrund' }, content: [p(text('Kunderne har bedt om det siden 2024.'))] },
      { type: 'decisionList', attrs: { localId: 'dl-1' }, content: [{ type: 'decisionItem', attrs: { localId: 'di-1', state: 'DECIDED' }, content: [text('Vi starter med MobilePay')] }] },
      { type: 'layoutSection', content: [
        { type: 'layoutColumn', attrs: { width: 50 }, content: [p(text('Venstre kolonne'))] },
        { type: 'layoutColumn', attrs: { width: 50 }, content: [p(text('Højre kolonne'))] },
      ] },
    ),
  },
});
const sub = await create('KCM', 'Sub-task', 'MobilePay callback endpoint', { parent: { key: story }, assignee: { accountId: me.accountId } });
const bug = await create('KCM', 'Bug', 'Beløb vises med punktum i stedet for komma', { priority: { name: 'Medium' }, labels: ['i18n'], components: [{ name: 'Web' }] });
const done = await create('KCM', 'Task', 'Opret MobilePay-aftale', { customfield_10016: 2 });
const wontDo = await create('KCM', 'Task', 'Support Dankort-only checkout');
const linked = await create('KCM', 'Story', 'Receipt e-mail after payment', { fixVersions: [{ id: v10.id }] });

// Image in a description: wiki markup through v2, so Jira makes the media node point at the attachment.
const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==', 'base64');
const form = new FormData();
form.append('file', new Blob([png], { type: 'image/png' }), 'kvittering.png');
await post(`rest/api/3/issue/${linked}/attachments`, form, { 'X-Atlassian-Token': 'no-check' });
await put(`rest/api/2/issue/${linked}`, {
  fields: { description: `h3. Kvittering\n\nSådan ser den ud:\n\n!kvittering.png|thumbnail!\n\nSpørg [~accountid:${me.accountId}] om teksten. Se også ${browse(story)}.` },
});
await post(`rest/api/3/issue/${linked}/remotelink`, { object: { url: 'https://example.com/wiki/spaces/PAY/pages/123', title: 'Kvitteringsdesign' } });
await post(`rest/api/3/issue/${linked}/remotelink`, { object: { url: 'https://example.com/receipts', title: 'Receipt examples' } });

// Links.
await link('Blocks', bug, story); // bug blocks story
await link('Duplicate', wontDo, bug);
await link('Relates', linked, done);
await link('Cloners', linked, story);

// Comments, one with a mention and a link to another issue.
await comment(story, doc(p(mention, text(' kan du kigge på gebyrerne? Det hænger sammen med '), { type: 'inlineCard', attrs: { url: browse(bug) } }, text('.'))));
await comment(bug, doc(p(text('Kan genskabes i Safari.'))));
await comment(bug, doc(p(text('Fixed in the formatter; needs a test.'))));

// Changelog: status, assignee, priority, sprint.
await move(sub, 'In Progress');
await move(done, 'In Progress');
await move(done, 'Done');
try {
  await move(wontDo, 'Done', { resolution: { name: "Won't Do" } });
} catch {
  console.log(`${wontDo}: the Done screen has no resolution field; closed as Done`);
  await move(wontDo, 'Done');
}
await put(`rest/api/3/issue/${bug}`, { fields: { priority: { name: 'Highest' } } });
await put(`rest/api/3/issue/${done}`, { fields: { assignee: { accountId: me.accountId } } });
await put(`rest/api/3/issue/${done}`, { fields: { assignee: null } });
await move(story, 'In Progress');

const board = (await get('rest/agile/1.0/board?projectKeyOrId=KCM')).values.find((b) => b.type === 'scrum');
const day = 86_400_000;
const sprint1 = await post('rest/agile/1.0/sprint', { name: 'KCM Sprint 1', originBoardId: board.id, goal: 'MobilePay i checkout',
  startDate: new Date(Date.now() - 3 * day).toISOString(), endDate: new Date(Date.now() + 11 * day).toISOString() });
const sprint2 = await post('rest/agile/1.0/sprint', { name: 'KCM Sprint 2', originBoardId: board.id });
await post(`rest/agile/1.0/sprint/${sprint1.id}/issue`, { issues: [story, sub, bug, done] });
await post(`rest/agile/1.0/sprint/${sprint1.id}`, { state: 'active' });
await post(`rest/agile/1.0/sprint/${sprint2.id}/issue`, { issues: [bug] }); // moved on: sprint history

// Worklogs (task 034).
await post(`rest/api/3/issue/${sub}/worklog`, { timeSpentSeconds: 7200, started: new Date(Date.now() - day).toISOString().replace('Z', '+0000'),
  comment: doc(p(text('Endpoint og signaturtjek'))) });
await post(`rest/api/3/issue/${story}/worklog`, { timeSpentSeconds: 1800, started: new Date().toISOString().replace('Z', '+0000') });

// ---- KTM: team-managed ----
const tEpic = await create('KTM', 'Epic', 'Onboarding', { description: doc(p(text('Nye brugere skal i gang på fem minutter.'))) });
const tStory = await create('KTM', 'Story', 'Velkomstmail', { parent: { key: tEpic }, labels: ['email'], customfield_10016: 3 });
const tSub = await create('KTM', 'Subtask', 'Skriv teksten på dansk og engelsk', { parent: { key: tStory } });
const tFeature = await create('KTM', 'Feature', 'Guided tour', { parent: { key: tEpic } });
const tBug = await create('KTM', 'Bug', 'Mail lands in spam', { priority: { name: 'High' } });
const tTask = await create('KTM', 'Task', 'Rydde op i gamle skabeloner');
await move(tStory, 'In Progress');
await move(tBug, 'In Progress');
await move(tBug, 'In Review');
await move(tSub, 'Done');
await move(tTask, 'Done');
await link('Blocks', tBug, tStory);
await comment(tBug, doc(p(text('SPF-posten mangler. '), mention)));
await put(`rest/api/3/issue/${tFeature}`, { fields: { assignee: { accountId: me.accountId } } });

console.log('Seeded KCM and KTM.');
