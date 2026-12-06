// Generated secrets (P4-10): four words off the list and a digit, fit for the contract's
// Passphrase (8–63 printable ASCII) and the passwords (12 or more), plain ASCII without l/1
// confusion; deterministic with an injected random source, different with the browser's.

import { describe, expect, it } from "vitest";
import { PASSPHRASE_PATTERN, PASSWORD_MIN } from "./boxConfig.ts";
import { browserRandom, generateSecret, WORDS, WORDS_PER_SECRET } from "./generate.ts";

describe("generated secrets", () => {
  it("every word is plain lowercase ASCII, 2–8 letters, without duplicates", () => {
    expect(WORDS.length).toBeGreaterThanOrEqual(200);
    expect(new Set(WORDS).size).toBe(WORDS.length);
    for (const word of WORDS) {
      expect(word).toMatch(/^[a-z]{2,8}$/);
    }
  });

  it("a secret is four words and a digit, hyphenated, and fits the passphrase and password rules", () => {
    let n = 0;
    const secret = generateSecret((max) => {
      n += 1;
      return n % max;
    });
    expect(secret).toBe(`${WORDS[1]}-${WORDS[2]}-${WORDS[3]}-${WORDS[4]}-5`);
    expect(secret.split("-")).toHaveLength(WORDS_PER_SECRET + 1);
    expect(secret).toMatch(PASSPHRASE_PATTERN);
    expect(secret.length).toBeGreaterThanOrEqual(PASSWORD_MIN);
    expect(generateSecret((max) => max - 1)).toBe(`${"zoo-".repeat(4)}9`);
  });

  it("the browser's randomness gives two different secrets of the same shape", () => {
    const a = generateSecret();
    const b = generateSecret();
    expect(a).toMatch(/^[a-z]+-[a-z]+-[a-z]+-[a-z]+-[0-9]$/);
    expect(a).not.toBe(b);
    for (let i = 0; i < 100; i++) {
      const value = browserRandom(7);
      expect(value).toBeGreaterThanOrEqual(0);
      expect(value).toBeLessThan(7);
    }
  });
});
