import { expect, test } from 'vitest';

// Longer than the reporter's 1500ms stall threshold: should publish test_stalled once, then pass.
test('takes a while', async () => {
  await new Promise((r) => setTimeout(r, 3000));
  expect(true).toBe(true);
});
