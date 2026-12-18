import { defineConfig } from 'vitest/config';

// One ES module build: `dist/feedback.js` for npm and for a `<script type="module">` tag, and the screenshot library
// in its own chunk, loaded on the first click (task 047 §1).
export default defineConfig({
  build: {
    target: 'es2022',
    minify: true,
    lib: { entry: 'src/index.ts', formats: ['es'], fileName: () => 'feedback.js' },
    rolldownOptions: { output: { chunkFileNames: 'screenshot-[hash].js', minify: true } },
  },
  test: { environment: 'jsdom', globals: true, include: ['test/**/*.test.ts'] },
});
