// Language auto-pick (ADR-017): nginx sends a visitor whose browser prefers Danish from an English page to its Danish
// twin (nginx.conf). This writes the pairs as an nginx map, dist/lang.conf, from the built pages' hreflang links, so
// they never drift from the HTML. The Dockerfile moves the file out of the served folder.
import { readdir, readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

async function htmlFiles(dir) {
  const out = [];
  for (const entry of await readdir(dir, { withFileTypes: true })) {
    const full = join(dir, entry.name);
    if (entry.isDirectory() && entry.name !== '_astro') out.push(...(await htmlFiles(full)));
    else if (entry.isFile() && entry.name.endsWith('.html')) out.push(full);
  }
  return out;
}

export default function lang() {
  return {
    name: 'kupro-lang',
    hooks: {
      'astro:build:done': async ({ dir, logger }) => {
        const root = fileURLToPath(dir);
        const pairs = [];
        for (const file of await htmlFiles(root)) {
          const html = await readFile(file, 'utf8');
          if (!/<html lang="en"/.test(html)) continue;
          const self = html.match(/<link rel="canonical" href="([^"]+)"/)?.[1];
          const da = html.match(/<link rel="alternate" hreflang="da" href="([^"]+)"/)?.[1];
          if (self && da) pairs.push([new URL(self).pathname, new URL(da).pathname]);
        }
        pairs.sort(([a], [b]) => a.localeCompare(b));
        const lines = pairs.map(([en, da]) => `    ${en} ${da};`);
        await writeFile(join(root, 'lang.conf'), `map $uri $da_twin {\n    default "";\n${lines.join('\n')}\n}\n`);
        logger.info(`lang.conf: ${pairs.length} English pages with a Danish twin`);
      },
    },
  };
}
