import { describe, expect, test } from 'vitest';

describe('basics', () => {
  test('passes', () => {
    expect(1 + 1).toBe(2);
  });

  test('fails on an assertion', () => {
    expect({ total: 3 }).toEqual({ total: 4 });
  });

  test('fails on a thrown error', () => {
    throw new TypeError('the order had no lines');
  });

  test.skip('is skipped', () => {});

  test.todo('is still to do');

  describe('nested', () => {
    test.each([1, 2])('row %i passes', (n) => {
      expect(n).toBeGreaterThan(0);
    });
  });
});
