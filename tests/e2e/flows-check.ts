// `bun run flows:check`: fails when a flow in flows.ts has no test tagged `@flow:<id>`, or a test tags a flow that
// isn't listed (ADR-023). Reads the spec sources; needs no stack.
import { readdirSync, readFileSync } from 'node:fs';
import { flows } from './flows';

const dir = new URL('./tests/', import.meta.url);
const tagged = new Set<string>();
for (const file of readdirSync(dir).filter((f) => f.endsWith('.spec.ts'))) {
  for (const [, id] of readFileSync(new URL(file, dir), 'utf8').matchAll(/@flow:([a-z0-9-]+)/g)) tagged.add(id!);
}

const listed = new Set(flows.map((f) => f.id));
const missing = flows.filter((f) => !f.gap && !tagged.has(f.id));
const unknown = [...tagged].filter((id) => !listed.has(id));
const gaps = flows.filter((f) => f.gap && !tagged.has(f.id));

for (const f of gaps) console.warn(`gap: ${f.id} (${f.area}: ${f.name}): ${f.gap}`);
for (const f of missing) console.error(`no test: ${f.id} (${f.area}: ${f.name}). Tag one with @flow:${f.id}.`);
for (const id of unknown) console.error(`not in flows.ts: @flow:${id}`);
if (missing.length || unknown.length) process.exit(1);
console.log(`flows OK: ${flows.length - gaps.length} of ${flows.length} covered, ${gaps.length} gap(s)`);
