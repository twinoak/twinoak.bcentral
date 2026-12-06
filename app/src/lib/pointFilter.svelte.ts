// Which point the operator is standing in (P4-14): the point view is a filter over the
// journal — selected in the Points card, shown as a chip with ✕ in the top bar, cleared with
// "All" — and the point the compose card's select defaults to is the one the operator last
// used in this session (sent or recorded with, or stood in). Session state, not stored: a
// filter is a way of looking at the journal, and a new session starts on "All". Both go when
// the incident changes: a point belongs to its incident.

import { onCurrentIncidentChange } from "./currentIncident.svelte.ts";

export interface PointFilter {
  id: string;
  // The point's title as it read when selected, for the chip in the bar (the bar is outside
  // the journal and does not derive the points itself).
  title: string;
}

let filter: PointFilter | null = $state(null);
let lastUsed: string | null = $state(null);

// The active filter, or null for "All".
export function pointFilter(): PointFilter | null {
  return filter;
}

// Select a point (the operator stands in it: it becomes the compose default too), or null
// for "All".
export function setPointFilter(point: PointFilter | null): void {
  filter = point;
  if (point !== null) {
    lastUsed = point.id;
  }
}

export function clearPointFilter(): void {
  filter = null;
}

// The point the compose card's select defaults to: the last one used in this session, or
// null for "No point".
export function lastUsedPointId(): string | null {
  return lastUsed;
}

// Called after every send or record from the compose card with the point it carried (null
// for none): the next one defaults to it.
export function noteUsedPoint(pointId: string | null | undefined): void {
  lastUsed = pointId === undefined || pointId === "" ? null : pointId;
}

onCurrentIncidentChange(() => {
  filter = null;
  lastUsed = null;
});
