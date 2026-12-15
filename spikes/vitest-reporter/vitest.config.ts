import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    include: ['sample/**/*.test.ts'],
    reporters: ['default', ['./bobcat-reporter.ts', { stallMs: 1500 }]],
  },
});
