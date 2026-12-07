// The courier handoff (P5-03, docs/open-questions.md 3.1): "Send by courier" on a given-up radio
// message records a copy by courier, phone or verbal with a point on it, and the hub writes the
// reason on the original as a give-up. From then on the message is the copy's business: the
// original stays given up in the journal, and no list asks for a decision on it again.
//
// The reason is a fixed text, not through t(), like the handover note and "Meld status": the
// rule below reads it back by the exact words, so it must not depend on the UI language or on a
// later edit of a translation. Danish, as the staff's journal is.

import type { Transport } from "./types.ts";

export type HandoffTransport = Exclude<Transport, "mesh">;

const HANDOFF_REASONS: Readonly<Record<HandoffTransport, string>> = {
  courier: "sendt via Bud",
  phone: "sendt via Telefon",
  verbal: "sendt via Mundtligt",
};

// The reason on the original of a copy that went by `transport`; null for the radio, which is a
// Retry and no handoff.
export function handoffReason(transport: Transport): string | null {
  return transport === "mesh" ? null : HANDOFF_REASONS[transport];
}

// Whether a give-up's reason is one written by the rule above.
export function isHandoffReason(text: string | null | undefined): boolean {
  return Object.values(HANDOFF_REASONS).some((reason) => reason === text);
}
