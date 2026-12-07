// Assignments (P4-14): a register entry — a radio, a person — is assigned to a point or
// released from it by an append-only `assignment` entry (contract/journal.schema.json:
// refersTo = the point, counterpartyId = the register entry, `assigned` true or false). The
// current assignments of a register entry are the points whose latest assignment entry for it
// says true; nothing is stored on the point or the contact. The one rule that follows from
// them — an incoming message is tagged with its sender's current assignments at the moment it
// arrives, nothing is guessed — lives here for what this device writes (a message_in by phone,
// courier or verbal) and is ported to the hub for the radio's messages
// (hub/BCentral.Hub.Core/Derive/Assignments.cs), so a message_in is tagged the same wherever it
// is written. Pure functions over entries, then the two writes.

import type { JournalStore } from "./journalStore.ts";
import { isPointOpen } from "./points.ts";
import { isLater } from "./status.ts";
import type { JournalEntry } from "./types.ts";

export class AssignmentError extends Error {
  constructor(message: string) {
    super(message);
    this.name = "AssignmentError";
  }
}

// The latest assignment entry per (point, register entry) pair among the entries stamped at
// or before `atMs` (every entry when `atMs` is undefined), latest by the journal's ordering
// (timestamp, deviceSeq, id — status.ts). Keyed by the point id, then the register entry id.
export function latestAssignments(
  entries: readonly JournalEntry[],
  atMs?: number,
): Map<string, Map<string, JournalEntry>> {
  const latest = new Map<string, Map<string, JournalEntry>>();
  for (const entry of entries) {
    if (
      entry.type !== "assignment" ||
      entry.refersTo === undefined ||
      entry.counterpartyId === undefined
    ) {
      continue;
    }
    if (atMs !== undefined && Date.parse(entry.timestamp) > atMs) {
      continue;
    }
    const byContact = latest.get(entry.refersTo) ?? new Map<string, JournalEntry>();
    const current = byContact.get(entry.counterpartyId);
    if (current === undefined || isLater(entry, current)) {
      byContact.set(entry.counterpartyId, entry);
    }
    latest.set(entry.refersTo, byContact);
  }
  return latest;
}

// The points a register entry is assigned to at `atMs` (now when undefined): the point ids
// whose latest assignment entry for it says true, in id order (ULIDs: the order the points
// were opened). Empty when none — untagged is normal.
export function currentAssignments(
  entries: readonly JournalEntry[],
  registerEntryId: string,
  atMs?: number,
): string[] {
  const points: string[] = [];
  for (const [pointId, byContact] of latestAssignments(entries, atMs)) {
    if (byContact.get(registerEntryId)?.assigned === true) {
      points.push(pointId);
    }
  }
  return points.sort();
}

// The register entries assigned to a point right now, in the order they were assigned
// (oldest assignment first).
export function assignedContacts(entries: readonly JournalEntry[], pointId: string): string[] {
  const byContact = latestAssignments(entries).get(pointId);
  if (byContact === undefined) {
    return [];
  }
  return [...byContact.values()]
    .filter((entry) => entry.assigned === true)
    .sort((a, b) => (a.id === b.id ? 0 : isLater(a, b) ? 1 : -1))
    .map((entry) => entry.counterpartyId ?? "");
}

// Every point's assigned contacts (assignedContacts per point), for the cards, the board and
// the handover: point id -> register entry ids.
export function assignmentsByPoint(entries: readonly JournalEntry[]): Map<string, string[]> {
  const map = new Map<string, string[]>();
  for (const pointId of latestAssignments(entries).keys()) {
    const contacts = assignedContacts(entries, pointId);
    if (contacts.length > 0) {
      map.set(pointId, contacts);
    }
  }
  return map;
}

// Every contact's current points (currentAssignments per contact), for the register's
// "Assigned to" column: register entry id -> point ids.
export function assignmentsByContact(entries: readonly JournalEntry[]): Map<string, string[]> {
  const map = new Map<string, string[]>();
  for (const byContact of latestAssignments(entries).values()) {
    for (const registerEntryId of byContact.keys()) {
      if (!map.has(registerEntryId)) {
        map.set(registerEntryId, currentAssignments(entries, registerEntryId));
      }
    }
  }
  for (const [registerEntryId, points] of [...map]) {
    if (points.length === 0) {
      map.delete(registerEntryId);
    }
  }
  return map;
}

// The tagging rule for an incoming message (the task's rule; sync-protocol.md, the
// single-writer table): `pointIds` = the sender's current assignments at arrival, absent when
// there are none. The hub applies the same rule to a radio message; this device applies it to
// a message by phone, courier or verbal it records by hand.
export function incomingTags(
  entries: readonly JournalEntry[],
  counterpartyId: string,
  atMs?: number,
): string[] | undefined {
  const points = currentAssignments(entries, counterpartyId, atMs);
  return points.length === 0 ? undefined : points;
}

// The tag of an outgoing message or a note: the one point the operator has selected in the
// compose card, or nothing (the select's "No point"). An empty choice is absent, never [].
export function chosenTags(pointId: string | null | undefined): string[] | undefined {
  return pointId === null || pointId === undefined || pointId === "" ? undefined : [pointId];
}

// --- the writes ---------------------------------------------------------------------------

async function requireOpenPoint(store: JournalStore, pointId: string): Promise<JournalEntry> {
  const stored = await store.getEntry(pointId);
  if (stored === undefined) {
    throw new AssignmentError(`entry ${pointId} is not in the journal`);
  }
  if (stored.type !== "point") {
    throw new AssignmentError(`entry ${pointId} is a ${stored.type}, not a point`);
  }
  if (!(await isPointOpen(store, stored.id))) {
    throw new AssignmentError(`point ${stored.id} is closed; reopen it to assign`);
  }
  return stored;
}

async function requireRegisterEntry(store: JournalStore, registerEntryId: string): Promise<void> {
  if ((await store.getRegisterEntry(registerEntryId)) === undefined) {
    throw new AssignmentError(`register entry ${registerEntryId} does not exist`);
  }
}

export interface AssignmentInput {
  operator: string;
  registerEntryId: string;
}

// Assigns a contact to an open point: appends `assignment` true, filed under the point's
// incident. Refused when the point is closed or not in the journal, when the contact is not
// in the register, or when the contact is assigned to the point already (the latest entry for
// the pair says true), so two clicks write one entry.
export async function assignContact(
  store: JournalStore,
  point: JournalEntry,
  input: AssignmentInput,
): Promise<JournalEntry> {
  const stored = await requireOpenPoint(store, point.id);
  await requireRegisterEntry(store, input.registerEntryId);
  if (
    currentAssignments(await store.entriesReferringTo(stored.id), input.registerEntryId).length > 0
  ) {
    throw new AssignmentError(
      `register entry ${input.registerEntryId} is already assigned to point ${stored.id}`,
    );
  }
  return await store.appendEntry({
    incidentId: stored.incidentId,
    operator: input.operator,
    type: "assignment",
    refersTo: stored.id,
    counterpartyId: input.registerEntryId,
    assigned: true,
  });
}

// Releases a contact from a point: appends `assignment` false. Allowed on a closed point too:
// closePoint releases everybody after the close (points.ts, P5-03), and a contact another device
// assigned while the close was on its way is released by hand. Refused
// when the contact is not assigned to the point now.
export async function releaseContact(
  store: JournalStore,
  point: JournalEntry,
  input: AssignmentInput,
): Promise<JournalEntry> {
  const stored = await store.getEntry(point.id);
  if (stored === undefined || stored.type !== "point") {
    throw new AssignmentError(`entry ${point.id} is not a point in the journal`);
  }
  if (
    currentAssignments(await store.entriesReferringTo(stored.id), input.registerEntryId).length ===
    0
  ) {
    throw new AssignmentError(
      `register entry ${input.registerEntryId} is not assigned to point ${stored.id}`,
    );
  }
  return await store.appendEntry({
    incidentId: stored.incidentId,
    operator: input.operator,
    type: "assignment",
    refersTo: stored.id,
    counterpartyId: input.registerEntryId,
    assigned: false,
  });
}
