// RFC 8785 as the app applies it (P4-16): the RFC's own examples, typed from its text, and the
// vectors shared with the hub (contract/examples/jcs/vectors.json) — the same function on both
// sides, or a signature made here would not verify there.

import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import { canonicalBytes, canonicalize } from "./jcs.ts";

interface Vector {
  name: string;
  input: unknown;
  expected: string;
}

// The members sorted, so JSON.stringify writes the canonical form (the reference the RFC names).
function sortedCopy(value: Record<string, unknown>): Record<string, unknown> {
  return Object.fromEntries(Object.entries(value).sort(([a], [b]) => (a < b ? -1 : 1)));
}

function sharedVectors(): Vector[] {
  const text = readFileSync(
    new URL("../../../contract/examples/jcs/vectors.json", import.meta.url),
    "utf8",
  );
  return (JSON.parse(text) as { vectors: Vector[] }).vectors;
}

describe("canonicalize (RFC 8785)", () => {
  it("sorts members by UTF-16 code units and writes no whitespace", () => {
    expect(canonicalize({ b: 1, a: { d: [1, 2, { z: null, y: true }], c: "x" } })).toBe(
      '{"a":{"c":"x","d":[1,2,{"y":true,"z":null}]},"b":1}',
    );
  });

  it("drops undefined members, refuses what has no JSON form", () => {
    expect(canonicalize({ list: [{ y: 2, x: 1 }, null], gone: undefined })).toBe(
      '{"list":[{"x":1,"y":2},null]}',
    );
    expect(() => canonicalize(undefined)).toThrow(TypeError);
    expect(() => canonicalize(Number.NaN)).toThrow(TypeError);
    expect(() => canonicalize(Number.POSITIVE_INFINITY)).toThrow(TypeError);
  });

  it("the RFC's §3.2.4 sample gives the RFC's output", () => {
    // The sample's string, character by character (the RFC writes it with JSON escapes):
    // € $ U+000F newline A ' B " \ \ " /
    const BS = String.fromCharCode(92);
    const Q = String.fromCharCode(34);
    const input = {
      // The RFC writes 333333333.33333329, which is the double 333333333.3333333.
      numbers: [Number("333333333.33333329"), 1e30, 4.5, 2e-3, 0.000000000000000000000000001],
      string: "€$\u000f\nA'B" + Q + BS + BS + Q + "/",
      literals: [null, true, false],
    };
    // The RFC's output: only the control characters, the quote and the backslash are escaped.
    const expectedString =
      Q + "€$" + BS + "u000f" + BS + "nA'B" + BS + Q + BS + BS + BS + BS + BS + Q + "/" + Q;
    expect(canonicalize(input)).toBe(
      '{"literals":[null,true,false],"numbers":[333333333.3333333,1e+30,4.5,0.002,1e-27],"string":' +
        expectedString +
        "}",
    );
    expect(canonicalize(input)).toBe(JSON.stringify(sortedCopy(input)));
  });

  it("the RFC's §3.2.3 sorting example: the smiley (a surrogate pair) before U+FB33, U+007F and U+0080 literal", () => {
    const input = {
      "€": "Euro Sign",
      "\r": "Carriage Return",
      "\u000a": "Newline",
      "1": "One",
      "\u0080": "Control\u007f",
      "😂": "Smiley",
      ö: "Latin Small Letter O With Diaeresis",
      דּ: "Hebrew Letter Dalet With Dagesh",
      "</script>": "Browser Challenge",
    };
    expect(canonicalize(input)).toBe(
      '{"\\n":"Newline","\\r":"Carriage Return","1":"One","</script>":"Browser Challenge","\u0080":"Control\u007f","ö":"Latin Small Letter O With Diaeresis","€":"Euro Sign","😂":"Smiley","דּ":"Hebrew Letter Dalet With Dagesh"}',
    );
  });

  it("every shared vector canonicalises to the expected form", () => {
    const vectors = sharedVectors();
    expect(vectors.length).toBeGreaterThanOrEqual(5);
    for (const vector of vectors) {
      expect(canonicalize(vector.input), vector.name).toBe(vector.expected);
    }
    expect(vectors.map((v) => v.name)).toContain("walkthrough-note-entry");
  });

  it("the bytes are the canonical form as UTF-8", () => {
    expect(new TextDecoder().decode(canonicalBytes({ a: "Nørregade" }))).toBe('{"a":"Nørregade"}');
    expect(canonicalBytes({ a: "€" }).length).toBe('{"a":"'.length + 3 + 2);
  });
});
