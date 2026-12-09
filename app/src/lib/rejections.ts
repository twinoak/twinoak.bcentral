// What a hub refused, as the sync popover lists it (P5-16): which kind of object, when, the
// first 60 characters of what it says, and the hub's reason as a sentence. The reasons are the
// contract's (contract/sync-api.openapi.yaml, RejectedObject.reason); rejections.test.ts walks
// that enum and fails on a reason without a sentence in both languages. Texts are i18n keys, so
// the component renders them through t().

import type { Rejection } from "../sync/syncClient.svelte.ts";

// The contract's reasons, in the contract's order.
export const REJECT_REASONS = [
  "invalid_schema",
  "not_your_device",
  "unknown_device",
  "hub_only",
  "unknown_incident",
  "device_seq_conflict",
  "device_revoked",
  "bad_signature",
  "signature_required",
  "key_rotated",
] as const;

export const REJECT_TEXT_LENGTH = 60;

// The sentence for a reason; a reason this build does not know (a newer hub) has one too.
export function rejectReasonKey(reason: string): string {
  return (REJECT_REASONS as readonly string[]).includes(reason)
    ? `sync.reject.${reason}`
    : "sync.reject.other";
}

export function rejectKindKey(kind: Rejection["kind"]): string {
  return `sync.reject.kind.${kind}`;
}

// The first 60 characters, whole ones (a letter outside the basic plane is one character); a
// line break reads as a space, so one refusal is one line.
export function firstCharacters(text: string, length = REJECT_TEXT_LENGTH): string {
  return Array.from(text.replace(/\s+/g, " ").trim()).slice(0, length).join("");
}
