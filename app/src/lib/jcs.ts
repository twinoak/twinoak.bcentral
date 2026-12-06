// RFC 8785, the JSON Canonicalization Scheme (P4-16; contract/sync-protocol.md "Signatures"):
// the one serialisation of a JSON value every implementation agrees on, so a signature made
// here verifies on the hub and the other way round. Members sorted by their UTF-16 code units,
// no whitespace, strings and numbers as ES6 JSON.stringify writes them — which is the RFC's
// reference, so JSON.stringify does the primitives and this file does the sorting. The hub's
// Merge/Jcs.cs is the same function; contract/examples/jcs/vectors.json holds the RFC's test
// vectors both sides pass (lib/jcs.test.ts). Two uses: the tiebreak between two versions of a
// mutable object (lib/canonical.ts) and the bytes an entry's signature covers
// (lib/entrySignature.ts).

type Json = string | number | boolean | null | Json[] | { [key: string]: Json };

// RFC 8785 §3.2.3: property names sorted by UTF-16 code units, which is what `<` does on
// JavaScript strings.
function sortedKeys(value: Record<string, Json>): string[] {
  return Object.keys(value).sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
}

export function canonicalize(value: unknown): string {
  if (value === null || typeof value !== "object") {
    const text = JSON.stringify(value);
    if (text === undefined) {
      throw new TypeError("value has no JSON form");
    }
    if (typeof value === "number" && !Number.isFinite(value)) {
      throw new TypeError("NaN and infinities are not JSON");
    }
    return text;
  }
  if (Array.isArray(value)) {
    return `[${value.map((item: unknown) => canonicalize(item)).join(",")}]`;
  }
  const record = value as Record<string, Json>;
  // A member whose value is undefined is absent (as JSON.stringify has it).
  const members = sortedKeys(record)
    .filter((key) => record[key] !== undefined)
    .map((key) => `${JSON.stringify(key)}:${canonicalize(record[key])}`);
  return `{${members.join(",")}}`;
}

// The canonical form as UTF-8: what a signature is made over.
export function canonicalBytes(value: unknown): Uint8Array {
  return new TextEncoder().encode(canonicalize(value));
}
