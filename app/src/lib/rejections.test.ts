// The hub's reasons as sentences (P5-16): every value of the contract's RejectedObject.reason
// has a sentence in both languages — the test reads the enum out of the contract itself, so a
// reason added there without a sentence fails here — and the list's text is the first 60
// characters.

import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";
import da from "../i18n/da.json";
import en from "../i18n/en.json";
import { firstCharacters, REJECT_REASONS, rejectKindKey, rejectReasonKey } from "./rejections.ts";

const CONTRACT = fileURLToPath(new URL("../../../contract/sync-api.openapi.yaml", import.meta.url));

// The values of one `enum:` of a schema in the contract, read off the YAML's lines: the schema's
// block, then the property's, then the list items (`- value`) or the inline list (`[a, b]`).
function contractEnum(schema: string, property: string): string[] {
  const lines = readFileSync(CONTRACT, "utf8").split(/\r?\n/);
  const start = lines.findIndex((line) => line === `    ${schema}:`);
  if (start < 0) {
    throw new Error(`${schema} is not in the contract`);
  }
  const values: string[] = [];
  let inProperty = false;
  let inEnum = false;
  for (const line of lines.slice(start + 1)) {
    if (/^ {4}\S/.test(line)) {
      break;
    }
    if (/^ {8}\S/.test(line)) {
      inProperty = line === `        ${property}:`;
      inEnum = false;
      continue;
    }
    if (!inProperty) {
      continue;
    }
    const inline = /^ {10}enum: \[(.*)\]$/.exec(line);
    if (inline !== null) {
      values.push(...(inline[1] ?? "").split(",").map((value) => value.trim()));
      continue;
    }
    if (line === "          enum:") {
      inEnum = true;
      continue;
    }
    const item = /^ {12}- (\S+)$/.exec(line);
    if (inEnum && item !== null) {
      values.push(item[1] ?? "");
    } else {
      inEnum = false;
    }
  }
  return values;
}

const languages: [string, Record<string, string>][] = [
  ["en", en],
  ["da", da],
];

describe("what the hub refused, as sentences (P5-16)", () => {
  it("every reason in the contract has a sentence in both languages", () => {
    const reasons = contractEnum("RejectedObject", "reason");
    // The reader found the enum: the ten reasons of today, key_rotated among them.
    expect(reasons.length).toBeGreaterThanOrEqual(10);
    expect(reasons).toContain("key_rotated");
    expect(reasons).toEqual([...REJECT_REASONS]);
    for (const reason of reasons) {
      const key = rejectReasonKey(reason);
      expect(key).toBe(`sync.reject.${reason}`);
      for (const [language, catalog] of languages) {
        expect(catalog[key], `${language}: ${key}`).toBeTypeOf("string");
        expect((catalog[key] ?? "").trim().endsWith("."), `${language}: ${key}`).toBe(true);
      }
    }
  });

  it("every kind in the contract has a word in both languages, and an unknown reason has a sentence too", () => {
    const kinds = contractEnum("RejectedObject", "kind");
    expect(kinds).toEqual(["entry", "incident", "register", "device"]);
    for (const kind of kinds) {
      for (const [language, catalog] of languages) {
        const key = rejectKindKey(kind as "entry");
        expect(catalog[key], `${language}: ${key}`).toBeTypeOf("string");
      }
    }
    expect(rejectReasonKey("a_reason_of_next_year")).toBe("sync.reject.other");
    for (const [language, catalog] of languages) {
      expect(catalog["sync.reject.other"], language).toBeTypeOf("string");
    }
  });

  it("key_rotated says what happened and where the entry is", () => {
    expect(en["sync.reject.key_rotated"]).toBe(
      "This device's key was replaced more than seven days ago. The entry stays on this device and in the export.",
    );
    expect(da["sync.reject.key_rotated"]).toContain("for mere end syv dage siden");
    expect(da["sync.reject.key_rotated"]).toContain("eksporten");
  });

  it("the text is the first 60 characters, whole ones, on one line", () => {
    const long = "Nr 4 melder vand i kælderen på Skolevej 12, pumpen kører, men kan ikke følge med";
    expect(firstCharacters(long)).toBe(long.slice(0, 60));
    expect(Array.from(firstCharacters(long))).toHaveLength(60);
    expect(firstCharacters("kort")).toBe("kort");
    expect(firstCharacters("to\nlinjer  her")).toBe("to linjer her");
    // A character outside the basic plane counts as one and is never cut in half.
    const flags = "🚒".repeat(70);
    expect(Array.from(firstCharacters(flags))).toHaveLength(60);
    expect(firstCharacters(flags)).toBe("🚒".repeat(60));
  });
});
