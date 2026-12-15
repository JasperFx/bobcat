import { expect, test } from 'vitest';

let attempts = 0;

// Fails on its first attempt and passes on the second: vitest's own in-process retry.
test('passes on retry', { retry: 2 }, () => {
  attempts++;
  expect(attempts).toBeGreaterThan(1);
});
