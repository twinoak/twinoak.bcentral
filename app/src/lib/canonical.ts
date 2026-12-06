// RFC 8785 (JSON Canonicalization Scheme) for the shapes this app holds, and the code-point
// comparison the contract's tiebreak uses (contract/sync-protocol.md, "Incidents, the register
// and the devices"): on equal `updatedAt` the version whose canonical form sorts higher wins,
// so every peer keeps the same one. The canonicaliser itself is lib/jcs.ts (P4-16: the same
// bytes a signature covers); this module keeps the tiebreak.

import { canonicalize } from "./jcs.ts";

export function canonicalJson(value: unknown): string {
  return canonicalize(value);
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
