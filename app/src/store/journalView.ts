// What the journal screen shows, derived from an incident's entries (P0-07; reshaped in
// P1-01). Pure functions over arrays, so the screen recomputes them on every reload and
// tests feed them the contract walkthrough. Nothing here is stored: status, open items and
// "last heard from" are read off the entries every time (contract: status is derived, never
// stored).
//
// The journal reads like a stack of message slips, newest on top (P1-01). A radio message is
// one row that carries its own delivery chain as a strip (sent, delivered — or given up —
// each with its time) derived from the status_change entries that refer to it — the screen
// shows it as two symbol slots (lib/statusSlots.ts, P3-03; two since P4-00), the print view
// as the words with times; those entries, and the old resend notes, are never rows of their
// own but the row's history, shown when the row is expanded. A message by phone, courier or
// verbal is a plain record (P3-07): its status is null, its strip and history empty, and it
// is never an undelivered item. The messages of one send-to-all (one batchId) fold into one
// row with counters.
// A corrected entry shows its latest correction's text as its text (currentText, P3-02), with
// the original and every correction one click away; a status_change that refers to the
// incident (closed / reopened) is a row, because it is an event of the incident itself.
// A message_out whose refersTo is a message_in answers it (Reply from the row, P1-02): the
// message row says which incoming message it answers, the incoming row which messages answer
// it; both are read off refersTo every time, nothing is stored on either entry.
// A point (P3-05) is never a row: its origin line carries a glyph, the Points card and the
// handover list it, the print block lists it at the end; its state (open / closed) is the
// latest closed / reopened status_change that refers to it, derived like a message's status.
// Nothing in an incoming message's text is read (text-protocol.md v2): an incoming row is an
// incoming row, whatever it says.
// An assignment (P4-14) is never a row: who is assigned to a point is read off the latest
// assignment per pair (store/assignments.ts) and shown as chips on the point. Selecting a
// point is a filter over the list (entriesForPoint, at the end of this file).

import { isHandoffReason } from "./handoff.ts";
import { DRILL_PREFIX } from "./outgoing.ts";
import { hasStatusChain, isLater, latestStatusChange, statusOf } from "./status.ts";
import type { JournalEntry, RegisterEntry, Status } from "./types.ts";

// Oldest first: the ordering status.ts uses to pick the latest status change: timestamp,
// then deviceSeq, then id.
export function compareEntries(a: JournalEntry, b: JournalEntry): number {
  if (a.id === b.id) {
    return 0;
  }
  return isLater(a, b) ? 1 : -1;
}

export function sortedOldestFirst(entries: readonly JournalEntry[]): JournalEntry[] {
  return [...entries].sort(compareEntries);
}

// Newest first: the order every list on the screen reads in (P1-01).
export function sortedNewestFirst(entries: readonly JournalEntry[]): JournalEntry[] {
  return [...entries].sort((a, b) => compareEntries(b, a));
}

export function entriesById(entries: readonly JournalEntry[]): Map<string, JournalEntry> {
  return new Map(entries.map((entry) => [entry.id, entry]));
}

// --- the current text of an entry (P3-02) ---------------------------------------------------

// Every correction by the id of the entry it corrects (its refersTo), in the order given.
export function correctionsByTarget(entries: readonly JournalEntry[]): Map<string, JournalEntry[]> {
  const map = new Map<string, JournalEntry[]>();
  for (const entry of entries) {
    if (entry.type !== "correction" || entry.refersTo === undefined) {
      continue;
    }
    const list = map.get(entry.refersTo) ?? [];
    list.push(entry);
    map.set(entry.refersTo, list);
  }
  return map;
}

// The versions of an entry's text, oldest first: the entry itself, then its corrections in
// ULID order (a ULID is minted at creation and time-ordered, so the highest is the latest
// correction, whatever the clock said). Empty when the entry was never corrected: a row
// without corrections has no history of versions to show.
export function textVersions(
  entry: JournalEntry,
  corrections: readonly JournalEntry[],
): JournalEntry[] {
  if (corrections.length === 0) {
    return [];
  }
  const sorted = [...corrections].sort((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
  return [entry, ...sorted];
}

// What an entry says now: the latest correction's text when it has corrections, else its own.
// The one place every screen (timeline, open items, handover, print) reads a text from, so
// a corrected entry reads the same everywhere. `corrections` is the list of corrections
// referring to the entry (buildTimeline's, or correctionsByTarget's).
export function currentText(entry: JournalEntry, corrections: readonly JournalEntry[]): string {
  const versions = textVersions(entry, corrections);
  const latest = versions[versions.length - 1] ?? entry;
  return latest.text ?? "";
}

// A text of a radio message split into the fixed "ØVELSE " prefix the text protocol put
// there in a drill and the operator's body; the prefix is empty when the text does not start
// with it (a real incident's message, an entry that is not a radio message). The prefix is
// not the operator's to edit: a correction keeps it (P3-02).
export function splitPrefix(message: JournalEntry, text: string): { prefix: string; body: string } {
  if (!hasStatusChain(message) || !text.startsWith(DRILL_PREFIX)) {
    return { prefix: "", body: text };
  }
  return { prefix: DRILL_PREFIX, body: text.slice(DRILL_PREFIX.length) };
}

// --- the status strip ----------------------------------------------------------------------

// What one segment of a message's strip says: a status with the time it was reached, or
// "waiting" when the latest status is sent and the receipt is still out, or "pending" when
// nothing has happened yet.
export type StripKind = "pending" | "sent" | "delivered" | "given_up" | "waiting";

export interface StripItem {
  kind: StripKind;
  // ISO timestamp of the transition; null for pending and waiting.
  at: string | null;
  // On a waiting item: the text of the latest `sent` ("attempt 2/3"), null on the first
  // attempt. Null on every other item.
  attempt: string | null;
  // The transition's own text — the operator's reason on a manual status, the outbox's
  // detail ("no ack after 3 attempts") — for the status column's tooltips (P3-03); null when
  // the transition has none (an empty text is none), and on pending and waiting.
  text: string | null;
}

// The statuses of a message's chain that the strip shows; pending is implicit (status.ts
// returns it when there is no status_change) and a stored `pending` (the contract's example
// writes one) is ignored, so a journal with them renders like one without.
const CHAIN: readonly Status[] = ["sent", "delivered", "given_up"];

function inChain(entry: JournalEntry): boolean {
  return (
    entry.type === "status_change" &&
    entry.newStatus !== undefined &&
    CHAIN.includes(entry.newStatus)
  );
}

// The transitions of the message's current run: from the last `sent` that starts afresh (a
// manual retry after given_up, or a status set by hand after a terminal one) to the end. A
// `sent` right after another `sent` is a resend attempt of the same run, not a new run.
export function currentRun(changes: readonly JournalEntry[]): JournalEntry[] {
  let start = 0;
  for (let i = 1; i < changes.length; i++) {
    if (changes[i]?.newStatus === "sent" && changes[i - 1]?.newStatus !== "sent") {
      start = i;
    }
  }
  return changes.slice(start);
}

// A transition's text for the strip: null when it has none or is empty.
function textOf(change: JournalEntry): string | null {
  return change.text === undefined || change.text === "" ? null : change.text;
}

// The strip of a message from its chain, oldest first. The first `sent` of the run gives the
// time; later `sent` entries (resends) only move the attempt text shown on "waiting".
export function statusStrip(changes: readonly JournalEntry[]): StripItem[] {
  const run = currentRun(changes.filter(inChain));
  if (run.length === 0) {
    return [{ kind: "pending", at: null, attempt: null, text: null }];
  }
  const items: StripItem[] = [];
  let attempt: string | null = null;
  for (const change of run) {
    const kind = change.newStatus as StripKind;
    if (kind === "sent" && items.some((item) => item.kind === "sent")) {
      attempt = change.text ?? attempt;
      continue;
    }
    items.push({ kind, at: change.timestamp, attempt: null, text: textOf(change) });
  }
  if (run[run.length - 1]?.newStatus === "sent") {
    items.push({ kind: "waiting", at: null, attempt, text: null });
  }
  return items;
}

// Whether a message was handed over (P5-03, handoff.ts): its latest transition is a give-up whose
// reason is the courier handoff's. A retry afterwards starts a new run and it is an ordinary
// message again.
export function isHandedOver(strip: readonly StripItem[]): boolean {
  const last = strip[strip.length - 1];
  return last?.kind === "given_up" && isHandoffReason(last.text);
}

// --- rows ----------------------------------------------------------------------------------

// One transition in a message's history: a status_change (never `pending`) or, from journals
// written before P1-01, a resend note; with the corrections that refer to it.
export interface HistoryItem {
  entry: JournalEntry;
  corrections: JournalEntry[];
}

export interface MessageView {
  entry: JournalEntry;
  // The chain's status of a radio message; null for a message by phone, courier or verbal,
  // which has none (P3-07): its column is empty and nothing lists it as open.
  status: Status | null;
  // The current run of a radio message's chain; empty for a message without a chain.
  strip: StripItem[];
  // Every transition, oldest first, the order the strip reads in; none without a chain.
  history: HistoryItem[];
  // Corrections of the message itself, oldest first.
  corrections: JournalEntry[];
  // The message_in this message answers (its refersTo), when that entry is in the list and is
  // a message_in; null otherwise.
  answers: JournalEntry | null;
}

export interface BatchCounters {
  total: number;
  // No `sent` yet.
  pending: number;
  // Reached `sent` in the current run (and possibly more).
  sent: number;
  // Reached `delivered`: the end of the chain.
  delivered: number;
  // Currently given up.
  givenUp: number;
}

// A row of the timeline. `entry` positions the row (time, operator): the entry itself, or
// for a batch its first message. `id` keys the row in the DOM.
export type TimelineRow =
  | {
      kind: "entry";
      id: string;
      // message_in, note, a status_change on the incident, or a correction whose target is
      // not in the list.
      entry: JournalEntry;
      corrections: JournalEntry[];
      // The message_out entries that answer this entry (their refersTo is this entry's id),
      // oldest first. Only a message_in is ever answered.
      answeredBy: JournalEntry[];
    }
  | { kind: "message"; id: string; entry: JournalEntry; message: MessageView }
  | {
      kind: "batch";
      id: string;
      entry: JournalEntry;
      batchId: string;
      // The operator's text without the "ØVELSE " prefix of a drill, the same for every
      // recipient.
      body: string;
      // True when the messages went out with the ØVELSE prefix (a drill incident, P1-05), so
      // the row can show the text as it went on the air.
      drill: boolean;
      // In the order the messages were stored, which is the transmission order.
      messages: MessageView[];
      counters: BatchCounters;
      // The slowest recipient's state: given_up when any has given up, else the least
      // advanced status along the chain.
      status: Status;
    };

// Whether a stored radio message went out with the drill prefix: its text starts with
// "ØVELSE " (text-protocol.md, Outgoing). Read off the text, which is what was on the air.
export function isDrillText(message: JournalEntry): boolean {
  return splitPrefix(message, message.text ?? "").prefix !== "";
}

// The drill prefix off a radio message's text; the text itself otherwise (text-protocol.md:
// the text is sent as typed, "ØVELSE <text>" in a drill).
export function bodyOf(message: JournalEntry): string {
  return splitPrefix(message, message.text ?? "").body;
}

// Least advanced first; given_up before everything, since it needs a hand. Delivered is the
// end of the chain. The incident's and the points' closed / reopened never occur on a message
// and are not ranked.
const RANK: Readonly<Partial<Record<Status, number>>> = {
  given_up: 0,
  pending: 1,
  sent: 2,
  delivered: 3,
};

// A batch is radio messages only (composeBatch), so every status here is one of the chain's;
// a null (no chain) cannot occur in a batch and counts for nothing. Delivered when every
// recipient is there (and for an empty list).
export function slowestStatus(messages: readonly MessageView[]): Status {
  let slowest: Status = "delivered";
  for (const message of messages) {
    if (message.status !== null && (RANK[message.status] ?? 3) < (RANK[slowest] ?? 3)) {
      slowest = message.status;
    }
  }
  return slowest;
}

export function batchCounters(messages: readonly MessageView[]): BatchCounters {
  const counters: BatchCounters = {
    total: messages.length,
    pending: 0,
    sent: 0,
    delivered: 0,
    givenUp: 0,
  };
  for (const message of messages) {
    const reached = new Set(message.strip.map((item) => item.kind));
    if (reached.has("sent")) {
      counters.sent += 1;
    }
    if (reached.has("delivered")) {
      counters.delivered += 1;
    }
    if (message.status === "given_up") {
      counters.givenUp += 1;
    }
    if (message.status === "pending") {
      counters.pending += 1;
    }
  }
  return counters;
}

export function buildTimeline(entries: readonly JournalEntry[]): TimelineRow[] {
  const byId = entriesById(entries);
  const sorted = sortedOldestFirst(entries);

  // What refers to what, each list oldest first.
  const transitions = new Map<string, JournalEntry[]>();
  const corrections = new Map<string, JournalEntry[]>();
  // message_in id -> the message_out entries answering it.
  const replies = new Map<string, JournalEntry[]>();
  const plain: JournalEntry[] = [];
  const messages: JournalEntry[] = [];

  function file(map: Map<string, JournalEntry[]>, key: string, entry: JournalEntry): void {
    const list = map.get(key) ?? [];
    list.push(entry);
    map.set(key, list);
  }

  for (const entry of sorted) {
    const target = entry.refersTo === undefined ? undefined : byId.get(entry.refersTo);
    switch (entry.type) {
      case "message_out":
        messages.push(entry);
        if (target?.type === "message_in") {
          file(replies, target.id, entry);
        }
        break;
      case "correction":
        if (target !== undefined) {
          file(corrections, target.id, entry);
        } else {
          plain.push(entry);
        }
        break;
      case "status_change":
        if (target !== undefined && hasStatusChain(target)) {
          if (entry.newStatus !== "pending") {
            file(transitions, target.id, entry);
          }
        } else if (entry.refersTo === entry.incidentId) {
          plain.push(entry);
        }
        // A status change of a message that is not in the list is telemetry of nothing
        // shown here; it stays in the data (export) and is not a row. One referring to a
        // message without a chain (P3-07) is ignored like one referring to a point: the
        // store never writes it.
        break;
      case "note":
        if (target !== undefined && hasStatusChain(target)) {
          file(transitions, target.id, entry);
        } else {
          plain.push(entry);
        }
        break;
      case "point":
      case "assignment":
        // A point is not a row (P3-05): its origin line shows it, the Points card lists it;
        // the closed / reopened status changes referring to it are dropped above with the
        // rest of the status changes that refer to no message. An assignment (P4-14) is not a
        // row either: the point's chips say who is assigned now.
        break;
      default:
        plain.push(entry);
    }
  }

  // A radio message's view carries its chain; a message by phone, courier or verbal has
  // none: null status, no strip, no history (P3-07).
  function view(message: JournalEntry): MessageView {
    const status = statusOf(entries, message);
    const history =
      status === null
        ? []
        : (transitions.get(message.id) ?? []).map((entry) => ({
            entry,
            corrections: corrections.get(entry.id) ?? [],
          }));
    const changes = history.map((item) => item.entry);
    const target = message.refersTo === undefined ? undefined : byId.get(message.refersTo);
    return {
      entry: message,
      status,
      strip: status === null ? [] : statusStrip(changes),
      history,
      corrections: corrections.get(message.id) ?? [],
      answers: target?.type === "message_in" ? target : null,
    };
  }

  const rows: TimelineRow[] = plain.map((entry) => ({
    kind: "entry",
    id: entry.id,
    entry,
    corrections: corrections.get(entry.id) ?? [],
    answeredBy: replies.get(entry.id) ?? [],
  }));

  // Messages sharing a batchId become one row; the batch is positioned by its first message.
  const batches = new Map<string, JournalEntry[]>();
  for (const message of messages) {
    if (message.batchId === undefined) {
      rows.push({ kind: "message", id: message.id, entry: message, message: view(message) });
      continue;
    }
    file(batches, message.batchId, message);
  }
  for (const [batchId, group] of batches) {
    const views = group.map(view);
    const first = views[0] as MessageView;
    rows.push({
      kind: "batch",
      id: batchId,
      entry: first.entry,
      batchId,
      body: bodyOf(first.entry),
      drill: isDrillText(first.entry),
      messages: views,
      counters: batchCounters(views),
      status: slowestStatus(views),
    });
  }

  return rows.sort((a, b) => compareEntries(b.entry, a.entry));
}

// The row that shows an entry: its own row, the batch it is a recipient of, or the row whose
// history or corrections hold it. Undefined when nothing on the timeline shows it.
export function findRow(rows: readonly TimelineRow[], entryId: string): TimelineRow | undefined {
  for (const row of rows) {
    if (row.id === entryId) {
      return row;
    }
    if (row.kind === "entry" && row.corrections.some((c) => c.id === entryId)) {
      return row;
    }
    const views = row.kind === "message" ? [row.message] : row.kind === "batch" ? row.messages : [];
    for (const view of views) {
      if (
        view.entry.id === entryId ||
        view.corrections.some((c) => c.id === entryId) ||
        view.history.some(
          (item) => item.entry.id === entryId || item.corrections.some((c) => c.id === entryId),
        )
      ) {
        return row;
      }
    }
  }
  return undefined;
}

// How many rows the operator has not seen: the ones not in the set of row ids that were on
// the timeline when they scrolled down from the top.
export function countNewRows(rows: readonly TimelineRow[], seen: ReadonlySet<string>): number {
  return rows.filter((row) => !seen.has(row.id)).length;
}

// --- undelivered messages --------------------------------------------------------------------

// A radio message_out that is not at the recipient's radio yet (text-protocol.md v2): pending
// or sent (the receipt still out), or given up, which the card flags rather than hides — unless
// it was handed over to a courier (isHandedOver, P5-03): the copy's point is the follow-up then.
// Delivered is the end of the chain and takes the message out of the list; whether it was
// acted on is a point's business. A message by phone, courier or verbal has no status and
// is never an item (P3-07): what it needs followed up is a point.
export const UNDELIVERED_STATUSES: readonly Status[] = ["pending", "sent", "given_up"];

// The statuses still waiting on the radio: the handover's undelivered list (its given-up list
// is the rest of UNDELIVERED_STATUSES).
export const WAITING_STATUSES: readonly Status[] = ["pending", "sent"];

export interface UndeliveredItem {
  message: JournalEntry;
  // The message's text as it reads now (currentText): the latest correction's, or its own.
  text: string;
  status: Status;
  givenUp: boolean;
  // The message's current run, as the timeline's view carries it: what the status column's
  // two slots are read off (P3-03).
  strip: StripItem[];
}

// Every status change of the chain by the message it refers to, oldest first (the order
// statusStrip reads a run in).
function transitionsByMessage(entries: readonly JournalEntry[]): Map<string, JournalEntry[]> {
  const map = new Map<string, JournalEntry[]>();
  for (const entry of sortedOldestFirst(entries)) {
    if (!inChain(entry) || entry.refersTo === undefined) {
      continue;
    }
    const list = map.get(entry.refersTo) ?? [];
    list.push(entry);
    map.set(entry.refersTo, list);
  }
  return map;
}

// Whether one message was handed over, read straight off the entries that refer to it (its
// incident's, or more): what the queue's "Retry all" asks, so it skips a message that went by
// courier (P5-17, docs/open-questions.md 4.6). The same rule as undeliveredItems below, and
// the hub's (Derive/Undelivered.cs, Handoff.IsHandedOver); contract/fixtures/undelivered.json
// holds both to one list.
export function isMessageHandedOver(
  entries: readonly JournalEntry[],
  message: JournalEntry,
): boolean {
  const changes = sortedOldestFirst(
    entries.filter((entry) => inChain(entry) && entry.refersTo === message.id),
  );
  return isHandedOver(statusStrip(changes));
}

// Undelivered messages per register entry (counterpartyId), oldest first within a group, and
// the groups in the order of their oldest item, oldest first (P4-00: the one that has waited
// longest is on top, like the handover's lists; docs/open-questions.md §2). Entries without
// a counterparty cannot occur for a message_out (the schema requires it) and are skipped; a
// message without a status chain (null: by phone, courier or verbal) is skipped too, and so
// is a delivered one (final).
export function undeliveredItems(entries: readonly JournalEntry[]): Map<string, UndeliveredItem[]> {
  const groups = new Map<string, UndeliveredItem[]>();
  const corrections = correctionsByTarget(entries);
  const transitions = transitionsByMessage(entries);
  for (const entry of sortedOldestFirst(entries)) {
    if (entry.type !== "message_out" || entry.counterpartyId === undefined) {
      continue;
    }
    const status = statusOf(entries, entry);
    if (status === null || !UNDELIVERED_STATUSES.includes(status)) {
      continue;
    }
    const strip = statusStrip(transitions.get(entry.id) ?? []);
    if (isHandedOver(strip)) {
      continue;
    }
    const items = groups.get(entry.counterpartyId) ?? [];
    items.push({
      message: entry,
      text: currentText(entry, corrections.get(entry.id) ?? []),
      status,
      givenUp: status === "given_up",
      strip,
    });
    groups.set(entry.counterpartyId, items);
  }
  return groups;
}

// --- points (P3-05) ---------------------------------------------------------------------------

export type PointState = "open" | "closed";

// A point as the screens show it: the point entry, the entry it was opened from, and its
// state read off the closed / reopened status changes that refer to it — open when none.
export interface PointView {
  point: JournalEntry;
  // The point's title as it reads now (currentText: a correction of the point corrects the
  // title).
  title: string;
  // The entry the point was opened from (its refersTo), when it is in the list.
  origin: JournalEntry | undefined;
  state: PointState;
  // When the point became open: the latest `reopened` when it was reopened and is open now,
  // else the point's own timestamp. What the age on the cards counts from.
  openedAt: string;
  // The latest `closed` when the point is closed now; null while open.
  closedAt: string | null;
  // Who closed it, and why (the closing status change's operator and text); null while open.
  closedBy: string | null;
  reason: string | null;
  // The newest timestamp among the point and every status change referring to it: what
  // "since last print" compares (printView.ts).
  changedAt: string;
}

function latestOf(timestamps: readonly string[]): string {
  let latest = "";
  for (const timestamp of timestamps) {
    if (latest === "" || Date.parse(timestamp) > Date.parse(latest)) {
      latest = timestamp;
    }
  }
  return latest;
}

// Every point of the list, oldest first (the point's own position), each with its origin
// and its state. The state is the latest status_change referring to the point (status.ts's
// ordering: timestamp, deviceSeq, id); only closed and reopened are read, anything else
// referring to a point is ignored.
export function pointsFor(entries: readonly JournalEntry[]): PointView[] {
  const byId = entriesById(entries);
  const corrections = correctionsByTarget(entries);
  const views: PointView[] = [];
  for (const point of sortedOldestFirst(entries)) {
    if (point.type !== "point" || point.refersTo === undefined) {
      continue;
    }
    const changes = entries.filter(
      (entry) =>
        entry.type === "status_change" &&
        entry.refersTo === point.id &&
        (entry.newStatus === "closed" || entry.newStatus === "reopened"),
    );
    const latest = latestStatusChange(changes, point.id);
    const closed = latest?.newStatus === "closed" ? latest : undefined;
    views.push({
      point,
      title: currentText(point, corrections.get(point.id) ?? []),
      origin: byId.get(point.refersTo),
      state: closed === undefined ? "open" : "closed",
      openedAt: latest?.newStatus === "reopened" ? latest.timestamp : point.timestamp,
      closedAt: closed?.timestamp ?? null,
      closedBy: closed?.operator ?? null,
      reason: closed?.text ?? null,
      changedAt: latestOf([point.timestamp, ...changes.map((change) => change.timestamp)]),
    });
  }
  return views;
}

// The point opened from an entry, when there is one (one point per origin entry: the first
// by the list's order wins should a journal ever carry two).
export function pointOf(points: readonly PointView[], entryId: string): PointView | undefined {
  return points.find((view) => view.point.refersTo === entryId);
}

// The open points oldest first (the one that has waited longest on top: the to-do list).
export function openPoints(points: readonly PointView[]): PointView[] {
  return points.filter((view) => view.state === "open");
}

// The closed points newest closed first.
export function closedPoints(points: readonly PointView[]): PointView[] {
  return points
    .filter((view) => view.state === "closed")
    .sort((a, b) => Date.parse(b.closedAt ?? "") - Date.parse(a.closedAt ?? ""));
}

// --- the point view (P4-14) --------------------------------------------------------------------

// The entry kinds that belong to the entry they refer to: a message's status changes, a
// point's closed / reopened and its assignments, a correction of any of them. They follow a
// kept entry into the filtered list, so a row reads as it does unfiltered (its slots, its
// chip, its history); a reply (a message_out whose refersTo is a message_in) does not — it is
// tagged, or it is not.
const FOLLOWS_TARGET: readonly JournalEntry["type"][] = [
  "status_change",
  "correction",
  "assignment",
];

// Selecting a point is a filter, nothing else: the entries tagged with it (`pointIds`), the
// point itself and the entry it was opened from, and what refers to one of those. The list is
// the incident's entries in the order given; "All" is the unfiltered list.
export function entriesForPoint(entries: readonly JournalEntry[], pointId: string): JournalEntry[] {
  const kept = new Set<string>();
  const point = entries.find((entry) => entry.id === pointId);
  if (point !== undefined) {
    kept.add(point.id);
    if (point.refersTo !== undefined) {
      kept.add(point.refersTo);
    }
  }
  for (const entry of entries) {
    if (entry.pointIds?.includes(pointId) === true) {
      kept.add(entry.id);
    }
  }
  let grew = true;
  while (grew) {
    grew = false;
    for (const entry of entries) {
      if (
        !kept.has(entry.id) &&
        entry.refersTo !== undefined &&
        kept.has(entry.refersTo) &&
        FOLLOWS_TARGET.includes(entry.type)
      ) {
        kept.add(entry.id);
        grew = true;
      }
    }
  }
  return entries.filter((entry) => kept.has(entry.id));
}

// --- last heard from --------------------------------------------------------------------------

// When each register entry was last heard from: the timestamp of its latest message_in, by
// the same ordering as everything else. Entries never heard from are absent from the map.
export function lastHeardFrom(entries: readonly JournalEntry[]): Map<string, string> {
  const latest = new Map<string, JournalEntry>();
  for (const entry of entries) {
    if (entry.type !== "message_in" || entry.counterpartyId === undefined) {
      continue;
    }
    const current = latest.get(entry.counterpartyId);
    if (current === undefined || isLater(entry, current)) {
      latest.set(entry.counterpartyId, entry);
    }
  }
  return new Map([...latest].map(([counterpartyId, entry]) => [counterpartyId, entry.timestamp]));
}

export interface LastHeard {
  entry: RegisterEntry;
  // ISO timestamp of the latest message_in, or null when never heard from.
  at: string | null;
}

// The register panel's order: the quiet ones on top, on purpose (it exists to show who has
// gone quiet; P1-01 left it the one list that is not newest first). Never heard from first,
// then the oldest contact first; ties broken by id so the order is stable between reloads.
export function sortedByLastHeard(
  register: readonly RegisterEntry[],
  heard: ReadonlyMap<string, string>,
): LastHeard[] {
  const rows: LastHeard[] = register.map((entry) => ({ entry, at: heard.get(entry.id) ?? null }));
  return rows.sort((a, b) => {
    if (a.at === null && b.at !== null) {
      return -1;
    }
    if (a.at !== null && b.at === null) {
      return 1;
    }
    if (a.at !== null && b.at !== null) {
      const byTime = Date.parse(a.at) - Date.parse(b.at);
      if (byTime !== 0) {
        return byTime;
      }
    }
    return a.entry.id < b.entry.id ? -1 : a.entry.id > b.entry.id ? 1 : 0;
  });
}
