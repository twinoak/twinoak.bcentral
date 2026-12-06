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

import type { JournalStore } from "./journalStore.ts";
import { latestStatusChange } from "./status.ts";
import type { Incident, JournalEntry, NewIncident } from "./types.ts";

export type IncidentState = "open" | "closed";

// A drill is an incident with `drill: true` (journal.schema.json); absent or false is a real
// incident, and so is no incident at all.
export function isDrill(incident: Incident | null | undefined): boolean {
  return incident?.drill === true;
}

// Real incidents and drills apart, each newest first: the switcher's two headings and the
// two export files (P1-05).
export function splitByDrill(incidents: readonly Incident[]): {
  real: Incident[];
  drills: Incident[];
} {
  const newestFirst = [...incidents].sort((a, b) => (a.createdAt < b.createdAt ? 1 : -1));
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

// The open incidents of the store, newest first (one is the rule; a journal merged from two
// devices may hold more, and the list says so).
export async function openIncidents(store: JournalStore): Promise<Incident[]> {
  const open: Incident[] = [];
  for (const incident of await store.allIncidents()) {
    if (await store.isIncidentOpen(incident.id)) {
      open.push(incident);
    }
  }
  return open.sort((a, b) => (a.createdAt < b.createdAt ? 1 : -1));
}

// Thrown when a create or a reopen would make a second open operation.
export class OneOpenOperationError extends IncidentStateError {
  readonly open: Incident;

  constructor(open: Incident) {
    super(`close the current operation first (“${open.name}” is open)`);
    this.name = "OneOpenOperationError";
    this.open = open;
  }
}

// Creates an incident, refused while one is open: close the current operation first.
export async function createIncident(store: JournalStore, input: NewIncident): Promise<Incident> {
  const [open] = await openIncidents(store);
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
  const [open] = await openIncidents(store);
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
