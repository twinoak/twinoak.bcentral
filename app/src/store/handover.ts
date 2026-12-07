// The writes the handover screen makes (P1-08), above the store: the handover note when the
// operator name changes, and the "send by courier" decision on a given-up message (recorded
// from the New record tab since P3-01; since P3-07 the copy is a plain record with a point on
// it). The status request to a quiet radio is a radio message: since P4-06 the hub writes it
// (`POST /radio/send` with STATUS_REQUEST_BODY, sync/radio.svelte.ts), as it writes the reason
// on the original of a courier copy (`POST /radio/give-up`). Everything here is an ordinary
// entry the journal already has (note, message_out, point); the data model is untouched.

import { suggestedTitle } from "../lib/pointTitle.ts";
import type { JournalStore } from "./journalStore.ts";
import { NON_MESH_TRANSPORTS } from "./manual.ts";
import { composeMessage } from "./outgoing.ts";
import { openPoint } from "./points.ts";
import type { JournalEntry, Transport } from "./types.ts";

export class HandoverError extends Error {
  constructor(message: string) {
    super(message);
    this.name = "HandoverError";
  }
}

// --- the handover note ---------------------------------------------------------------------

// The one note a handover writes: "handover: ‹old› → ‹new›", as the task spells it. Not
// through t(): the journal says the same thing whatever the UI language, so a later reader
// (the hub, a human) finds every handover by the same words.
export function handoverNoteText(from: string, to: string): string {
  return `handover: ${from} → ${to}`;
}

// Whether an entry is the handover note above (the board reads the operator on duty off the
// latest one, P4-13): a note whose text has the fixed shape, whatever the names. Read by the
// exact words, not by a guess: the note is written here and nowhere else.
export function isHandoverNote(entry: JournalEntry): boolean {
  return entry.type === "note" && /^handover: .+ → .+$/.test(entry.text ?? "");
}

export interface HandoverInput {
  incidentId: string;
  // The operator leaving, as the settings had the name.
  from: string;
  // The operator taking over, as typed.
  to: string;
}

// Appends the handover note, stamped with the operator taking over (the one who signs the
// handover in). Returns null and writes nothing when the name did not change; an empty new
// name is refused.
export async function recordHandover(
  store: JournalStore,
  input: HandoverInput,
): Promise<JournalEntry | null> {
  const to = input.to.trim();
  if (to === "") {
    throw new HandoverError("the operator taking over needs a name");
  }
  const from = input.from.trim();
  if (from === to) {
    return null;
  }
  return await store.appendEntry({
    incidentId: input.incidentId,
    operator: to,
    type: "note",
    text: handoverNoteText(from, to),
  });
}

// --- the status request --------------------------------------------------------------------

// The text of a status request as it goes on the air: "Meld status". The field reads it on
// Danish phones, so it is the same word in every UI language and never goes through t()
// (like the ØVELSE prefix, outgoing.ts). The hub composes and sends it (the drill prefix is
// the hub's too).
export const STATUS_REQUEST_BODY = "Meld status";

// --- send by courier -----------------------------------------------------------------------

export interface ResendOptions {
  operator: string;
  // The transport the copy goes by: phone, courier or verbal. "Send by courier" opens the
  // record form with courier chosen (P3-01); the operator may change it before recording.
  transport: Transport;
  // The copy's text, prefilled with the original's body and possibly edited.
  body: string;
  // The point the copy is tagged with (P4-14): the compose card's select, prefilled with the
  // original's; null for none.
  pointId?: string | null;
}

export interface CourierHandoff {
  // The copy: a plain message_out on the chosen transport to the same recipient (P3-07: no
  // status).
  copy: JournalEntry;
  // The point opened on the copy, titled from its text: the follow-up the chain used to be.
  point: JournalEntry;
}

// The decision "send by courier" on a given-up radio message, recorded from the New record
// tab (P3-01): a plain message_out on a non-radio transport to the same recipient, and a point
// opened on it so the follow-up is not lost (P3-07: a courier copy has no status chain to
// watch; "the courier is not back" is a point). The reason on the original
// (handoff.ts, a given-up by hand, P4-00) is a mesh status change and therefore the hub's to
// write (P4-06, sync/index.ts resendByHand asks it after this). The original stays given up —
// that is what a radio message that did not get through is — and leaves the lists that ask for
// a decision (P5-03): the copy's point is the follow-up. The radio is refused: a copy over the mesh is a Retry, not a resend; and only a
// radio message can be given up, so only one can be resent this way.
export async function resendByHand(
  store: JournalStore,
  original: JournalEntry,
  options: ResendOptions,
): Promise<CourierHandoff> {
  if (original.type !== "message_out" || original.counterpartyId === undefined) {
    throw new HandoverError(`entry ${original.id} is not an outgoing message`);
  }
  if (!NON_MESH_TRANSPORTS.includes(options.transport)) {
    throw new HandoverError(
      `a resend by hand goes by phone, courier or verbal, not ${options.transport}`,
    );
  }
  if ((await store.statusOf(original.id)) !== "given_up") {
    throw new HandoverError(`message ${original.id} is not given up`);
  }
  const { message: copy } = await composeMessage(store, {
    incidentId: original.incidentId,
    operator: options.operator,
    counterpartyId: original.counterpartyId,
    transport: options.transport,
    body: options.body,
    pointId: options.pointId,
  });
  const point = await openPoint(store, copy, {
    operator: options.operator,
    title: suggestedTitle(copy.text ?? ""),
  });
  return { copy, point };
}
