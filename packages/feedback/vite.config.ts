import { defineConfig } from 'vitest/config';

// One ES module build: `dist/feedback.js` for npm and for a `<script type="module">` tag, and the screenshot library
// in its own chunk, loaded on the first click (task 047 §1). `dist/embed.js` is the one-line install: it has no
// exports, so it also runs as a classic script, and it shares no code with the widget, so it stays one small file.
export default defineConfig({
  build: {
    target: 'es2022',
    minify: true,
    lib: { entry: { feedback: 'src/index.ts', embed: 'src/embed.ts' }, formats: ['es'], fileName: (_, name) => `${name}.js` },
    rolldownOptions: { output: { chunkFileNames: 'screenshot-[hash].js', minify: true } },
  },
  test: { environment: 'jsdom', globals: true, include: ['test/**/*.test.ts'] },
});
