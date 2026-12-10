// Incidents above the store (P0-07): open or closed, derived from the status_change entries
// that refer to the incident itself (schema: refersTo is "an incident (closed/reopened)"),
// and the writes that move it. An incident with no status_change is open. Nothing is
// stored on the incident; the latest status_change wins, as for a message. Whether an
// incident is a drill (P1-05) is the one thing that is stored on it, fixed at creation.
//
// One operation (da: indsats) is open per hub at a time (P4-14; journal.schema.json, the
// incident's description): the things going on at once are points inside it, with radios
// assigned to them. So an incident cannot be created, and a closed one cannot be reopened,
// while any incident is open — the one rule here that reads the whole list. `incident` stays
// the word in code and contract; the UI says operation / indsats.
//
// That rule is each device's own, so a journal merged from two devices that were apart can hold
// more than one open operation (P5-27; contract/sync-protocol.md, "More than one open
// operation"). Nothing is refused or merged then; one rule says which is *the* open one, here,
// on the board and in the hub's inbox alike (hub: Derive/OpenOperations.cs): an open operation
// has been open since its latest `reopened` status change, or since its own createdAt when it
// was never closed, and the open operation is the one that has been open the longest, equal
// times (as instants) decided by the lower id. Every other open one is "also open", and the
// screens say so until someone closes it. contract/fixtures/open-operations.json is the one
// list of cases both sides are tested on.

import type { JournalStore } from "./journalStore.ts";
import { isLater, latestStatusChange } from "./status.ts";
import type { Incident, JournalEntry, NewIncident } from "./types.ts";

export type IncidentState = "open" | "closed";

// A drill is an incident with `drill: true` (journal.schema.json); absent or false is a real
// incident, and so is no incident at all.
export function isDrill(incident: Incident | null | undefined): boolean {
  return incident?.drill === true;
}

// Newest first by createdAt (as instants), equal times by the higher id: the one order every
// list of operations that is not about "open" is read in (P5-27: a sort with no second key is
// no order for two operations created in the same instant).
export function compareNewestFirst(a: Incident, b: Incident): number {
  const byTime = Date.parse(b.createdAt) - Date.parse(a.createdAt);
  if (byTime !== 0) {
    return byTime;
  }
  return a.id < b.id ? 1 : a.id > b.id ? -1 : 0;
}

// Real incidents and drills apart, each newest first: the switcher's two headings and the
// two export files (P1-05).
export function splitByDrill(incidents: readonly Incident[]): {
  real: Incident[];
  drills: Incident[];
} {
  const newestFirst = [...incidents].sort(compareNewestFirst);
  return {
    real: newestFirst.filter((incident) => !isDrill(incident)),
    drills: newestFirst.filter(isDrill),
  };
}

export function incidentStateOf(
  entries: readonly JournalEntry[],
  incidentId: string,
): IncidentState {
  const latest = latestStatusChange(entries, incidentId);
  return latest?.newStatus === "closed" ? "closed" : "open";
}

export class IncidentStateError extends Error {
  constructor(message: string) {
    super(message);
    this.name = "IncidentStateError";
  }
}

export interface IncidentChange {
  operator: string;
  // Why, in the operator's words ("Strømmen tilbage 20:52"); omitted when empty.
  text?: string;
}

function reason(text: string | undefined): string | undefined {
  const trimmed = text?.trim();
  return trimmed === undefined || trimmed === "" ? undefined : trimmed;
}

// --- more than one open operation (P5-27) -----------------------------------------------------

// An open operation and the time it has been open since: its latest `reopened` status change's
// timestamp, or its own createdAt when it was never closed.
export interface OpenOperation {
  incident: Incident;
  openSince: string;
}

// Since when the incident has been open, or null when it is closed. `entries` are the entries
// to read its status changes from — the journal's, or just those referring to it.
export function openSinceOf(incident: Incident, entries: readonly JournalEntry[]): string | null {
  if (latestStatusChange(entries, incident.id)?.newStatus === "closed") {
    return null;
  }
  let reopened: JournalEntry | undefined;
  for (const entry of entries) {
    if (
      entry.type === "status_change" &&
      entry.refersTo === incident.id &&
      entry.newStatus === "reopened" &&
      (reopened === undefined || isLater(entry, reopened))
    ) {
      reopened = entry;
    }
  }
  return reopened?.timestamp ?? incident.createdAt;
}

// Open the longest first; equal times (as instants) by the lower id.
export function compareOpenOperations(a: OpenOperation, b: OpenOperation): number {
  const byTime = Date.parse(a.openSince) - Date.parse(b.openSince);
  if (byTime !== 0) {
    return byTime;
  }
  return a.incident.id < b.incident.id ? -1 : a.incident.id > b.incident.id ? 1 : 0;
}

// The open operations of a journal in the rule's order: the first is *the* open operation, the
// rest are also open. Empty when none is open.
export function openOperationsOf(
  incidents: readonly Incident[],
  entries: readonly JournalEntry[],
): OpenOperation[] {
  const open: OpenOperation[] = [];
  for (const incident of incidents) {
    const openSince = openSinceOf(incident, entries);
    if (openSince !== null) {
      open.push({ incident, openSince });
    }
  }
  return open.sort(compareOpenOperations);
}

// The open operations of the store in the rule's order (one is the rule; a journal merged from
// two devices may hold more, and the screens say so).
export async function openOperations(store: JournalStore): Promise<OpenOperation[]> {
  const open: OpenOperation[] = [];
  for (const incident of await store.allIncidents()) {
    const openSince = openSinceOf(incident, await store.entriesReferringTo(incident.id));
    if (openSince !== null) {
      open.push({ incident, openSince });
    }
  }
  return open.sort(compareOpenOperations);
}

// The open incidents of the store, the open operation first.
export async function openIncidents(store: JournalStore): Promise<Incident[]> {
  return (await openOperations(store)).map((open) => open.incident);
}

// Thrown when a create or a reopen would make one more open operation. `open` is the open
// operation by the rule, `openSince` the time it has been open since (two of one name are told
// apart by it).
export class OneOpenOperationError extends IncidentStateError {
  readonly open: Incident;
  readonly openSince: string;

  constructor(open: OpenOperation) {
    super(
      `close the current operation first (“${open.incident.name}”, open since ${open.openSince}, is open)`,
    );
    this.name = "OneOpenOperationError";
    this.open = open.incident;
    this.openSince = open.openSince;
  }
}

// Creates an incident, refused while any is open: close the current operation first.
export async function createIncident(store: JournalStore, input: NewIncident): Promise<Incident> {
  const [open] = await openOperations(store);
  if (open !== undefined) {
    throw new OneOpenOperationError(open);
  }
  return await store.createIncident(input);
}

// Appends status_change -> closed, referring to the incident, filed under the incident.
// Refuses when the incident is already closed, so two operators cannot close it twice.
export async function closeIncident(
  store: JournalStore,
  incident: Incident,
  change: IncidentChange,
): Promise<JournalEntry> {
  if (!(await store.isIncidentOpen(incident.id))) {
    throw new IncidentStateError(`incident ${incident.id} is already closed`);
  }
  return await store.appendEntry({
    incidentId: incident.id,
    operator: change.operator,
    type: "status_change",
    refersTo: incident.id,
    newStatus: "closed",
    text: reason(change.text),
  });
}

// Appends status_change -> reopened. Refuses when the incident is open, and while another one
// is (one operation at a time).
export async function reopenIncident(
  store: JournalStore,
  incident: Incident,
  change: IncidentChange,
): Promise<JournalEntry> {
  if (await store.isIncidentOpen(incident.id)) {
    throw new IncidentStateError(`incident ${incident.id} is open`);
  }
  const [open] = await openOperations(store);
  if (open !== undefined) {
    throw new OneOpenOperationError(open);
  }
  return await store.appendEntry({
    incidentId: incident.id,
    operator: change.operator,
    type: "status_change",
    refersTo: incident.id,
    newStatus: "reopened",
    text: reason(change.text),
  });
}
