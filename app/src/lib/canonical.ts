// RFC 8785 (JSON Canonicalization Scheme) for the shapes this app holds, and the code-point
// comparison the contract's tiebreak uses (contract/sync-protocol.md, "Incidents, the register
// and the devices"): on equal `updatedAt` the version whose canonical form sorts higher wins,
// so every peer keeps the same one. Members sorted by code point, no whitespace; strings and
// numbers as JSON.stringify writes them, which is the RFC's serialisation for the strings and
// the integers the journal's shapes carry (the hub's Canonical does the same, P4-02).

type Json = string | number | boolean | null | Json[] | { [key: string]: Json };

function sortedKeys(value: Record<string, Json>): string[] {
  // JS compares strings by UTF-16 code unit; for keys in the Basic Multilingual Plane (every
  // key of the contract) that is the code-point order the RFC asks for.
  return Object.keys(value).sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
}

export function canonicalJson(value: unknown): string {
  if (value === null || typeof value !== "object") {
    const text = JSON.stringify(value);
    if (text === undefined) {
      throw new TypeError("value has no JSON form");
    }
    return text;
  }
  if (Array.isArray(value)) {
    return `[${value.map((item: unknown) => canonicalJson(item)).join(",")}]`;
  }
  const record = value as Record<string, Json>;
  const members = sortedKeys(record)
    .filter((key) => record[key] !== undefined)
    .map((key) => `${JSON.stringify(key)}:${canonicalJson(record[key])}`);
  return `{${members.join(",")}}`;
}

// Whether `candidate` replaces `held` under the newest-wins rule: a later `updatedAt`, or the
// same instant and a canonical form that sorts higher. Equal objects never replace each other.
export function newerWins<T extends { updatedAt: string }>(candidate: T, held: T): boolean {
  const byTime = Date.parse(candidate.updatedAt) - Date.parse(held.updatedAt);
  if (byTime !== 0) {
    return byTime > 0;
  }
  const a = canonicalJson(candidate);
  const b = canonicalJson(held);
  return a > b;
}
