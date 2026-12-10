// The board (P4-13): the projector view of what the journal knows, as pure rules over what
// the stores already derive — nothing here is stored, parsed out of a text or guessed. The
// page (pages/BoardPage.svelte) reads the journal through the same functions the journal and
// the handover screens use (store/journalView.ts, store/handoverView.ts) and arranges it for a
// wall: which incident the board shows, the open points with the ones closed in the last ten
// minutes struck through at the bottom, the undelivered messages with a running send-to-all as
// one row with its progress, the last twelve lines, the operator on duty off the latest handover
// note, the two sizes from the URL, the staleness of the stream, and the box's time off the
// `Date` header of `/auth/me`.

import type { MessageView, PointView, TimelineRow } from "../store/journalView.ts";
import {
  closedPoints,
  compareEntries,
  currentText,
  isHandedOver,
  openPoints,
} from "../store/journalView.ts";
import { isHandoverNote } from "../store/handover.ts";
import { compareOpenOperations, type OpenOperation } from "../store/incidents.ts";
import type { Incident, JournalEntry } from "../store/types.ts";
import type { SyncPhase } from "../sync/syncClient.svelte.ts";

// --- the size -------------------------------------------------------------------------------

// Two sizes for two rooms: `l` is the design's scale × 1.75 (a 28 px root), `xl` × 2.25 (36 px);
// styles/tokens.css keys the root on `data-board-size`. The task's `?size=l|xl` is read from the
// hash's query (`#/board?size=xl`, where a hash router keeps it) and from the page's own query
// (`/?size=xl#/board`); anything else is `l`.
export type BoardSize = "l" | "xl";
export const BOARD_SIZES: readonly BoardSize[] = ["l", "xl"];
export const DEFAULT_BOARD_SIZE: BoardSize = "l";

function isBoardSize(value: string | null): value is BoardSize {
  return value !== null && (BOARD_SIZES as readonly string[]).includes(value);
}

export function boardSizeFrom(hash: string, search: string): BoardSize {
  const query = hash.indexOf("?");
  const inHash = query === -1 ? null : new URLSearchParams(hash.slice(query + 1)).get("size");
  if (isBoardSize(inHash)) {
    return inHash;
  }
  const inSearch = new URLSearchParams(search).get("size");
  return isBoardSize(inSearch) ? inSearch : DEFAULT_BOARD_SIZE;
}

// --- the incident ---------------------------------------------------------------------------

// Which incident the board shows: the open operation, whatever this browser has selected
// (P5-03: nobody switches incidents on a wall). One incident is open per hub at a time
// (journal.schema.json); should a merged journal hold more, the one that has been open the
// longest, equal times by the lower id (P5-27, store/incidents.ts — the rule the switcher and
// the hub's inbox pick by too, so the wall, the table and the radio's records stay with one
// operation when a second arrives); none when none is. `open` is every open operation with the
// time it has been open since, in any order.
export function pickBoardIncident(open: readonly OpenOperation[]): Incident | null {
  return [...open].sort(compareOpenOperations)[0]?.incident ?? null;
}

// --- the points -----------------------------------------------------------------------------

// A point stays on the board struck through for this long after it was closed, then goes.
export const RECENTLY_CLOSED_MS = 10 * 60_000;

export interface BoardPoint {
  view: PointView;
  // True for a point closed within RECENTLY_CLOSED_MS: shown struck through at the bottom.
  closed: boolean;
}

// The open points oldest first (the one that has waited longest on top, as on the handover),
// then the ones closed in the last ten minutes, newest closed first, struck through.
export function boardPoints(points: readonly PointView[], nowMs: number): BoardPoint[] {
  const open = openPoints(points).map((view) => ({ view, closed: false }));
  const recent = closedPoints(points)
    .filter(
      (view) => view.closedAt !== null && nowMs - Date.parse(view.closedAt) < RECENTLY_CLOSED_MS,
    )
    .map((view) => ({ view, closed: true }));
  return [...open, ...recent];
}

// --- the undelivered messages -----------------------------------------------------------------

export type BoardUndeliveredState = "waiting" | "givenUp";

export interface BoardProgress {
  delivered: number;
  total: number;
  givenUp: number;
}

export interface BoardUndelivered {
  // The message id, or the batch id for a send-to-all.
  id: string;
  kind: "message" | "batch";
  // The entry that positions the row (the message, or the batch's first message): its time
  // and age.
  entry: JournalEntry;
  // The recipient's register entry id; null for a batch (the row says "To all (n)").
  counterpartyId: string | null;
  // The text as it reads now (the latest correction's); a batch's body without the prefix.
  text: string;
  // A batch's messages went out with the drill prefix (the row shows it as it went on the air).
  drill: boolean;
  state: BoardUndeliveredState;
  // On a waiting message: the latest resend attempt's text ("attempt 2/3"), null on the first.
  attempt: string | null;
  // A batch's progress ("12/25 delivered", and the given-up count); null for a single message.
  progress: BoardProgress | null;
}

function waitingAttempt(view: MessageView): string | null {
  return view.strip.find((item) => item.kind === "waiting")?.attempt ?? null;
}

// The radio messages not yet at their recipient's radio (store/journalView.ts
// UNDELIVERED_STATUSES: pending, sent with the receipt still out, given up), oldest first. A
// send-to-all with any message still undelivered is one row with its progress: waiting while
// any recipient is still pending or sent, given up once nothing waits and some gave up; a batch
// every recipient of which is delivered is gone like a delivered message. A message handed over
// to a courier is gone too, and counts as neither waiting nor given up in its batch (P5-03). A
// message by phone, courier or verbal has no status and is never here (P3-07).
export function boardUndelivered(rows: readonly TimelineRow[]): BoardUndelivered[] {
  const items: BoardUndelivered[] = [];
  for (const row of rows) {
    if (row.kind === "message") {
      const view = row.message;
      if (view.status === null || view.status === "delivered" || isHandedOver(view.strip)) {
        continue;
      }
      items.push({
        id: view.entry.id,
        kind: "message",
        entry: view.entry,
        counterpartyId: view.entry.counterpartyId ?? null,
        text: currentText(view.entry, view.corrections),
        drill: false,
        state: view.status === "given_up" ? "givenUp" : "waiting",
        attempt: view.status === "given_up" ? null : waitingAttempt(view),
        progress: null,
      });
    } else if (row.kind === "batch") {
      const { counters } = row;
      const handedOver = row.messages.filter((view) => isHandedOver(view.strip)).length;
      if (counters.delivered + handedOver >= counters.total) {
        continue;
      }
      const waiting = counters.total - counters.delivered - counters.givenUp;
      items.push({
        id: row.id,
        kind: "batch",
        entry: row.entry,
        counterpartyId: null,
        text: row.body,
        drill: row.drill,
        state: waiting > 0 ? "waiting" : "givenUp",
        attempt: null,
        progress: {
          delivered: counters.delivered,
          total: counters.total,
          givenUp: counters.givenUp - handedOver,
        },
      });
    }
  }
  return items.sort((a, b) => compareEntries(a.entry, b.entry));
}

// --- the latest lines -----------------------------------------------------------------------

// How many of the journal's rows the third column shows, newest first.
export const LATEST_ROWS = 12;

export function latestRows(rows: readonly TimelineRow[]): TimelineRow[] {
  return rows.slice(0, LATEST_ROWS);
}

// --- the operator on duty -------------------------------------------------------------------

// Who is on duty: the operator of the latest handover note (store/handover.ts: the note is
// stamped with the operator taking over), else the one who opened the incident. Null without
// an incident.
export function operatorOnDuty(
  entries: readonly JournalEntry[],
  incident: Incident | null,
): string | null {
  let latest: JournalEntry | undefined;
  for (const entry of entries) {
    if (isHandoverNote(entry) && (latest === undefined || compareEntries(entry, latest) > 0)) {
      latest = entry;
    }
  }
  if (latest !== undefined) {
    return latest.operator;
  }
  return incident?.createdBy ?? null;
}

// --- the staleness --------------------------------------------------------------------------

// The board's own rule, tighter than the chip's two minutes (sync/hubs.ts STALE_AFTER_MS): on
// a wall nobody watches a small chip, so after this long without a word from the stream (an
// event or a heartbeat, every 15 s) a full-width band says so.
export const BOARD_STALE_AFTER_MS = 30_000;

//   live        the stream is open and spoke within BOARD_STALE_AFTER_MS
//   connecting  nothing heard yet: the first round is under way
//   silent      the stream is open and has been silent longer
//   lost        the client lost the stream and is retrying (P5-03: a sentence of its own, not a
//               count from zero); after BOARD_STALE_AFTER_MS without a word it is silent too
//   offline     no hub answers (the sync client's unreachable)
//   loggedOut   the hub wants a login or is in setup mode: the gate shows its card
export type BoardFreshness = "live" | "connecting" | "silent" | "lost" | "offline" | "loggedOut";

export function boardFreshness(
  phase: SyncPhase,
  lastHeardAt: number | null,
  nowMs: number,
): BoardFreshness {
  switch (phase) {
    case "unreachable":
      return "offline";
    case "loggedOut":
    case "setup":
      return "loggedOut";
    case "stale":
      return lastHeardAt !== null && nowMs - lastHeardAt > BOARD_STALE_AFTER_MS ? "silent" : "lost";
    case "live":
      return lastHeardAt !== null && nowMs - lastHeardAt > BOARD_STALE_AFTER_MS ? "silent" : "live";
    case "idle":
    case "syncing":
    default:
      return lastHeardAt === null
        ? "connecting"
        : nowMs - lastHeardAt > BOARD_STALE_AFTER_MS
          ? "silent"
          : "live";
  }
}

// --- the box's time ---------------------------------------------------------------------------

// The offset to add to this PC's clock to read the box's, from the `Date` header of an answer
// of `/auth/me` (RFC 7231 HTTP-date, whole seconds): the header was stamped somewhere between
// the request leaving and the answer arriving, so the midpoint of the two local times stands
// for it, and the second it names is taken at its middle. Null when the header is missing or
// not a date — the clock then falls back to this PC's and says so.
export function offsetFromDateHeader(
  header: string | null,
  sentAtMs: number,
  receivedAtMs: number,
): number | null {
  if (header === null) {
    return null;
  }
  const serverMs = Date.parse(header);
  if (Number.isNaN(serverMs)) {
    return null;
  }
  const midpoint = sentAtMs + (receivedAtMs - sentAtMs) / 2;
  return Math.round(serverMs + 500 - midpoint);
}

// How often the board re-reads the box's time while the stream is live.
export const CLOCK_RECALIBRATE_MS = 10 * 60_000;

// How long the pointer may rest before the board hides it.
export const CURSOR_HIDE_MS = 3_000;
