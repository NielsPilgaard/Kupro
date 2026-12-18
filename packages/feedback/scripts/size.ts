// The core bundle stays under 15 kB gzip (task 047 §1); the screenshot library is a separate chunk loaded on click.
import { gzipSync } from 'node:zlib';
import { readFileSync } from 'node:fs';

const LIMIT = 15 * 1024;
const bytes = gzipSync(readFileSync(new URL('../dist/feedback.js', import.meta.url))).length;
console.log(`dist/feedback.js: ${(bytes / 1024).toFixed(1)} kB gzip (limit ${LIMIT / 1024} kB)`);
if (bytes > LIMIT) {
  console.error('The core bundle is over its budget: keep heavy code in a lazily loaded chunk.');
  process.exit(1);
}
