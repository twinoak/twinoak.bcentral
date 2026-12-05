// The status column (P3-03; two slots since P4-00): the state of a radio message read off two
// fixed slots at the right of its row — sent · delivered — one symbol each, always in the same
// place, with no times in the list (the times are the slots' tooltips and the row's
// history). One pure rule per thing, like lib/journalRows.ts, so the timeline, the handover
// lists and the undelivered card agree and a test can hold every state. The words of the
// tooltips are lib/journalText.ts's (slotText); the drawing is components/SlotSymbol.svelte.
// A message by phone, courier or verbal has no chain and no slots (P3-07): its column is
// empty, like an incoming row's.
//
// Four shapes, so colour is never the only cue (docs/design.md): a hollow circle (not yet),
// a filled circle (done), a hollow circle with a clock (sent, the receipt still out, a resend
// pending) and a cross (given up, in the first slot the message did not reach — the delivered
// slot once it was sent; the slots before it stay filled). Delivered is the end of the chain
// (text-protocol.md v2): two filled circles say the message is at the recipient's radio.

import type { BatchCounters, StripItem } from "../store/journalView.ts";
import type { ChipTint } from "./journalRows.ts";

export const SLOT_NAMES = ["sent", "delivered"] as const;
export type SlotName = (typeof SLOT_NAMES)[number];

export type SlotShape = "hollow" | "filled" | "clock" | "cross";

export type SlotTint = ChipTint;

export interface Slot {
  name: SlotName;
  shape: SlotShape;
  // The tint the symbol is drawn in: neutral (--rule-2) when not yet, ok when done, warn on
  // the clock, danger on the cross. High contrast drops the tints; the shapes stay.
  tint: SlotTint;
  // ISO timestamp of the transition when the slot is done or crossed; null otherwise.
  at: string | null;
  // The transition's text when the slot is done or crossed: the operator's reason on a
  // manual status, the outbox's detail on a given-up; null when there is none.
  text: string | null;
  // On a clock: the latest resend attempt's text ("attempt 2/3"), null on the first attempt.
  attempt: string | null;
}

// The two slots of a radio message from its strip (store/journalView.ts statusStrip: the
// current run, oldest first). Every radio message has both; a pending message (no sent yet)
// is two hollow circles. The text of a reached or crossed slot is the transition's own — the
// radio's detail, or the operator's reason on a given-up set by hand.
export function statusSlots(strip: readonly StripItem[]): Slot[] {
  const givenUp = strip.find((item) => item.kind === "given_up");
  const waiting = strip.find((item) => item.kind === "waiting");
  let crossed = false;
  return SLOT_NAMES.map((name) => {
    const reached = strip.find((item) => item.kind === name);
    if (reached !== undefined) {
      return {
        name,
        shape: "filled",
        tint: "ok",
        at: reached.at,
        text: reached.text,
        attempt: null,
      };
    }
    if (givenUp !== undefined && !crossed) {
      crossed = true;
      return {
        name,
        shape: "cross",
        tint: "danger",
        at: givenUp.at,
        text: givenUp.text,
        attempt: null,
      };
    }
    if (name === "delivered" && waiting !== undefined) {
      return {
        name,
        shape: "clock",
        tint: "warn",
        at: null,
        text: null,
        attempt: waiting.attempt,
      };
    }
    return { name, shape: "hollow", tint: "neutral", at: null, text: null, attempt: null };
  });
}

// A batch row's slot: a count instead of a symbol, "23/25", in the done tint once every
// recipient reached the state and plain until then.
export interface CountSlot {
  name: SlotName;
  n: number;
  total: number;
  tint: ChipTint;
}

export function countSlots(counters: BatchCounters): CountSlot[] {
  return SLOT_NAMES.map((name) => {
    const n = counters[name];
    return {
      name,
      n,
      total: counters.total,
      tint: counters.total > 0 && n === counters.total ? "ok" : "neutral",
    };
  });
}
