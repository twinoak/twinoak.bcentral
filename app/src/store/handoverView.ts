// What the handover screen shows (P1-08): everything that is open, derived from the
// incident's entries and the register on every reload, like journalView.ts. Nothing here is
// stored and nothing is parsed out of a text: a message is undelivered when its derived
// status says so, an incoming message is unanswered when no entry refers to it, a radio is
// quiet when the journal has nothing from it within the blind time.
//
// The five lists, each oldest first (the overdue one on top; this screen exists to find it):
//   points       open points (P3-05): the staff's to-do list, first of the five
//   undelivered  radio message_out entries still waiting on the radio (pending / sent); a
//                message by phone, courier or verbal has no status and is in neither list
//                (P3-07) — its follow-up is a point; a delivered one is done (text-protocol.md
//                v2: delivered is the end of the chain)
//   givenUp      radio message_out entries whose status is given_up: the ones that need a
//                decision (retry, send by courier, or leave it); one already sent by courier
//                is decided and not here (P5-03)
//   unanswered   message_in entries nobody has answered: no message_out carries their id as
//                refersTo (a reply, P1-02); nothing in their text is read
//   quiet        contacts with a radio not heard from within the blind time, quietest first
//                (P3-06: a person without a radio cannot be quiet on the radio)

import {
  WAITING_STATUSES,
  buildTimeline,
  compareEntries,
  isHandedOver,
  openPoints,
  pointsFor,
  sortedByLastHeard,
  type LastHeard,
  type MessageView,
  type PointView,
  type TimelineRow,
} from "./journalView.ts";
import { radioContacts } from "./register.ts";
import type { JournalEntry, RegisterEntry } from "./types.ts";

// Every outgoing message's view off the timeline, one per message_out: a batch is opened up,
// since each recipient's message has its own status and is its own item here.
export function messageViews(rows: readonly TimelineRow[]): MessageView[] {
  const views: MessageView[] = [];
  for (const row of rows) {
    if (row.kind === "message") {
      views.push(row.message);
    } else if (row.kind === "batch") {
      views.push(...row.messages);
    }
  }
  return views;
}

function oldestFirst(views: readonly MessageView[]): MessageView[] {
  return [...views].sort((a, b) => compareEntries(a.entry, b.entry));
}

// Still waiting on the radio: pending or sent. Given up is a list of its own. A view with no
// status (null: a message by phone, courier or verbal, P3-07) is in neither, and neither is
// a delivered one (final).
export function undeliveredOrders(views: readonly MessageView[]): MessageView[] {
  return oldestFirst(
    views.filter((view) => view.status !== null && WAITING_STATUSES.includes(view.status)),
  );
}

export function givenUpOrders(views: readonly MessageView[]): MessageView[] {
  return oldestFirst(
    views.filter((view) => view.status === "given_up" && !isHandedOver(view.strip)),
  );
}

function answeredIds(entries: readonly JournalEntry[]): Set<string> {
  const answered = new Set<string>();
  for (const entry of entries) {
    if (entry.type === "message_out" && entry.refersTo !== undefined) {
      answered.add(entry.refersTo);
    }
  }
  return answered;
}

export function unansweredIncoming(entries: readonly JournalEntry[]): JournalEntry[] {
  const answered = answeredIds(entries);
  return entries
    .filter((entry) => entry.type === "message_in" && !answered.has(entry.id))
    .sort(compareEntries);
}

export interface HandoverLists {
  // The open points, oldest first (journalView.ts pointsFor: a point's position is its own
  // timestamp, not its latest reopening).
  points: PointView[];
  undelivered: MessageView[];
  givenUp: MessageView[];
  unanswered: JournalEntry[];
}

export function buildHandover(entries: readonly JournalEntry[]): HandoverLists {
  const views = messageViews(buildTimeline(entries));
  return {
    points: openPoints(pointsFor(entries)),
    undelivered: undeliveredOrders(views),
    givenUp: givenUpOrders(views),
    unanswered: unansweredIncoming(entries),
  };
}

export interface QuietOptions {
  // The moment the silence is measured from, milliseconds since the epoch.
  nowMs: number;
  // The blind time (settings): silence longer than this is quiet.
  blindAfterMs: number;
}

// Contacts with a radio not heard from in longer than the blind time, in the "last heard
// from" panel's order: never heard first, then the oldest contact first. A contact without
// a radio is never listed: there is no radio to be quiet and no status request to send.
export function quietRadios(
  register: readonly RegisterEntry[],
  heard: ReadonlyMap<string, string>,
  options: QuietOptions,
): LastHeard[] {
  return sortedByLastHeard(radioContacts(register), heard).filter(
    (row) => row.at === null || options.nowMs - Date.parse(row.at) > options.blindAfterMs,
  );
}
