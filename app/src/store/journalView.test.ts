// The journal screen's derivations against contract/examples/walkthrough.json and a
// send-to-all fixture: the phase-0 walkthrough as a stack of slips, newest on top, with the
// status strip on each radio message and its transitions folded into a history (P1-01), the
// courier record a plain row with none (P3-07); the batch row with its counters; the
// undelivered messages per register entry (P4-00); "last heard from". Everything is a pure
// function of the entries, so "derived live" is shown by appending an entry to the array and
// deriving again.

import { describe, expect, it } from "vitest";
import { loadWalkthrough } from "../test-support/walkthrough.ts";
import {
  batchCounters,
  bodyOf,
  buildTimeline,
  closedPoints,
  compareEntries,
  correctionsByTarget,
  countNewRows,
  currentRun,
  currentText,
  findRow,
  isDrillText,
  lastHeardFrom,
  openPoints,
  pointOf,
  pointsFor,
  slowestStatus,
  sortedByLastHeard,
  sortedNewestFirst,
  sortedOldestFirst,
  splitPrefix,
  statusStrip,
  textVersions,
  undeliveredItems,
  UNDELIVERED_STATUSES,
  WAITING_STATUSES,
  type MessageView,
  type TimelineRow,
} from "./journalView.ts";
import { incidentStateOf } from "./incidents.ts";
import type { JournalEntry, RegisterEntry, Status } from "./types.ts";

const walkthrough = loadWalkthrough();
const INCIDENT = "01JB8ZK3QX9V2M4N6P8R0T2W4Z";
const HANS = "01JB8ZK3QX9V2M4N6P8R0T2W50";
const DEVICE = "01JB8ZK3QX9V2M4N6P8R0T2W4Y";

// The walkthrough's entries by their role, so the tests read like the walkthrough.
const W = {
  order1: "01JB8ZK3QX9V2M4N6P8R0T2W51",
  order1Pending: "01JB8ZK3QX9V2M4N6P8R0T2W52",
  order1Sent: "01JB8ZK3QX9V2M4N6P8R0T2W53",
  order1Delivered: "01JB8ZK3QX9V2M4N6P8R0T2W54",
  freeTextIn: "01JB8ZK3QX9V2M4N6P8R0T2W57",
  note: "01JB8ZK3QX9V2M4N6P8R0T2W58",
  courier2: "01JB8ZK3QX9V2M4N6P8R0T2W59",
  courier2Point: "01JB8ZK3QX9V2M4N6P8R0T2W60",
  courier2PointClosed: "01JB8ZK3QX9V2M4N6P8R0T2W61",
  noteCorrection: "01JB8ZK3QX9V2M4N6P8R0T2W62",
  incidentClosed: "01JB8ZK3QX9V2M4N6P8R0T2W63",
  // P4-14: Hans assigned to the courier point, and his message of 19:12 tagged with it.
  hansAssigned: "01JB8ZK3QX9V2M4N6P8R0T2W64",
  taggedIn: "01JB8ZK3QX9V2M4N6P8R0T2W65",
};

function entry(id: string): JournalEntry {
  const found = walkthrough.entries.find((candidate) => candidate.id === id);
  if (found === undefined) {
    throw new Error(`no walkthrough entry ${id}`);
  }
  return found;
}

// Fixture ids: 26 characters, unique per n.
function id(n: number): string {
  return `01JB8ZK3QX9V2M4N6P8R0T3${n.toString(32).toUpperCase().padStart(3, "0")}`;
}

function at(minute: number, second = 0): string {
  const m = String(minute).padStart(2, "0");
  const s = String(second).padStart(2, "0");
  return `2026-10-28T20:${m}:${s}Z`;
}

let seq = 100;

function statusChange(options: {
  refersTo: string;
  to: JournalEntry["newStatus"];
  at: string;
  text?: string;
  operator?: string;
}): JournalEntry {
  seq += 1;
  return {
    id: id(seq),
    incidentId: INCIDENT,
    deviceId: DEVICE,
    deviceSeq: seq,
    timestamp: options.at,
    clockTrust: "manual",
    operator: options.operator ?? "Thomas",
    type: "status_change",
    refersTo: options.refersTo,
    newStatus: options.to,
    text: options.text,
  };
}

// A radio message: the text as typed (text protocol v2), with the drill prefix in a drill.
function messageOut(options: {
  counterpartyId: string;
  text: string;
  at: string;
  batchId?: string;
  refersTo?: string;
}): JournalEntry {
  seq += 1;
  return {
    id: id(seq),
    incidentId: INCIDENT,
    deviceId: DEVICE,
    deviceSeq: seq,
    timestamp: options.at,
    clockTrust: "manual",
    operator: "Thomas",
    type: "message_out",
    transport: "mesh",
    counterpartyId: options.counterpartyId,
    batchId: options.batchId,
    refersTo: options.refersTo,
    text: options.text,
  };
}

// A message by phone, courier or verbal: a plain record, no prefix (P3-07).
function plainOut(options: {
  counterpartyId: string;
  text: string;
  at: string;
  transport: "phone" | "courier" | "verbal";
  refersTo?: string;
}): JournalEntry {
  seq += 1;
  return {
    id: id(seq),
    incidentId: INCIDENT,
    deviceId: DEVICE,
    deviceSeq: seq,
    timestamp: options.at,
    clockTrust: "manual",
    operator: "Thomas",
    type: "message_out",
    transport: options.transport,
    counterpartyId: options.counterpartyId,
    refersTo: options.refersTo,
    text: options.text,
  };
}

function messageIn(options: { counterpartyId: string; text: string; at: string }): JournalEntry {
  seq += 1;
  return {
    id: id(seq),
    incidentId: INCIDENT,
    deviceId: DEVICE,
    deviceSeq: seq,
    timestamp: options.at,
    clockTrust: "manual",
    operator: "Thomas",
    type: "message_in",
    transport: "phone",
    counterpartyId: options.counterpartyId,
    text: options.text,
  };
}

function note(options: { text: string; at: string; refersTo?: string }): JournalEntry {
  seq += 1;
  return {
    id: id(seq),
    incidentId: INCIDENT,
    deviceId: DEVICE,
    deviceSeq: seq,
    timestamp: options.at,
    clockTrust: "manual",
    operator: "Thomas",
    type: "note",
    refersTo: options.refersTo,
    text: options.text,
  };
}

function point(options: { refersTo: string; text: string; at: string }): JournalEntry {
  seq += 1;
  return {
    id: id(seq),
    incidentId: INCIDENT,
    deviceId: DEVICE,
    deviceSeq: seq,
    timestamp: options.at,
    clockTrust: "manual",
    operator: "Thomas",
    type: "point",
    refersTo: options.refersTo,
    text: options.text,
  };
}

function rowFor(rows: readonly TimelineRow[], entryId: string): TimelineRow {
  const row = rows.find((candidate) => candidate.id === entryId);
  if (row === undefined) {
    throw new Error(`no row ${entryId}`);
  }
  return row;
}

function messageRow(rows: readonly TimelineRow[], entryId: string): MessageView {
  const row = rowFor(rows, entryId);
  if (row.kind !== "message") {
    throw new Error(`row ${entryId} is a ${row.kind}, not a message`);
  }
  return row.message;
}

function strip(view: MessageView): string[] {
  return view.strip.map((item) =>
    [item.kind, item.at ?? "", item.attempt ?? ""].filter((part) => part !== "").join(" "),
  );
}

describe("ordering", () => {
  it("reads oldest first by timestamp, then deviceSeq, then id, whatever order the entries came in", () => {
    const shuffled = [...walkthrough.entries].reverse();
    const sorted = sortedOldestFirst(shuffled);
    // By timestamp: the two P4-14 entries (12, 13) were appended to the file but happened at
    // 19:10:30 and 19:12, between the point (8) and its closing (9).
    expect(sorted.map((e) => e.deviceSeq)).toEqual([1, 2, 3, 4, 5, 6, 7, 8, 12, 13, 9, 10, 11]);
    expect(compareEntries(entry(W.order1), entry(W.order1))).toBe(0);
    expect(compareEntries(entry(W.order1), entry(W.order1Pending))).toBeLessThan(0);
    expect(compareEntries(entry(W.incidentClosed), entry(W.note))).toBeGreaterThan(0);
  });

  it("newest first is the same order reversed", () => {
    const newest = sortedNewestFirst(walkthrough.entries);
    expect(newest.map((e) => e.deviceSeq)).toEqual(
      sortedOldestFirst(walkthrough.entries)
        .map((e) => e.deviceSeq)
        .reverse(),
    );
  });
});

describe("timeline of the walkthrough (P1-01; text protocol v2 since P4-00)", () => {
  const rows = buildTimeline([...walkthrough.entries].reverse());

  it("is one row per slip, newest on top: incident close, the tagged message in, the courier record, the note, the reply in, the order", () => {
    expect(rows.map((row) => row.id)).toEqual([
      W.incidentClosed,
      W.taggedIn,
      W.courier2,
      W.note,
      W.freeTextIn,
      W.order1,
    ]);
    expect(rows.map((row) => row.kind)).toEqual([
      "entry",
      "entry",
      "message",
      "entry",
      "entry",
      "message",
    ]);
  });

  it("no status change of a message is a row; the incident's close is, since it refers to the incident", () => {
    const statusRows = rows.filter((row) => row.entry.type === "status_change");
    expect(statusRows.map((row) => row.id)).toEqual([W.incidentClosed]);
    expect(statusRows[0]?.entry.refersTo).toBe(INCIDENT);
    expect(incidentStateOf(walkthrough.entries, INCIDENT)).toBe("closed");
    for (const row of rows) {
      if (row.kind === "entry") {
        expect(row.corrections.every((c) => c.type === "correction")).toBe(true);
      }
    }
  });

  it("a radio message carries its strip: the order sent · delivered, and delivered is the end; the courier record has no status, no strip (P3-07)", () => {
    const order1 = messageRow(rows, W.order1);
    expect(order1.status).toBe("delivered");
    expect(order1.entry.text).toBe("Meld status for Nørregade");
    expect(strip(order1)).toEqual(["sent 2026-10-28T19:00:02Z", "delivered 2026-10-28T19:00:09Z"]);
    const courier2 = messageRow(rows, W.courier2);
    expect(courier2.entry.transport).toBe("courier");
    expect(courier2.entry.text).toBe("Pumpe på vej til nr 4 med Peter på cykel");
    expect(courier2.status).toBeNull();
    expect(courier2.strip).toEqual([]);
  });

  it("the transitions are the row's history, oldest first, with operator and reason; a stored pending is not among them; a plain record has none", () => {
    const order1 = messageRow(rows, W.order1);
    expect(order1.history.map((item) => item.entry.id)).toEqual([W.order1Sent, W.order1Delivered]);
    expect(order1.history.every((item) => item.corrections.length === 0)).toBe(true);
    const courier2 = messageRow(rows, W.courier2);
    expect(courier2.history).toEqual([]);
    // Its follow-up is the walkthrough's point, which is no row and no history.
    expect(entry(W.courier2Point).type).toBe("point");
    expect(entry(W.courier2PointClosed).refersTo).toBe(W.courier2Point);
  });

  it("the reply from the field is an ordinary incoming row: nothing in its text is read, no status moved because of it", () => {
    const reply = rowFor(rows, W.freeTextIn);
    expect(reply.kind).toBe("entry");
    expect(reply.entry.text).toBe("Alle ok, kælder i nr 4 har vand");
    expect(messageRow(rows, W.order1).status).toBe("delivered");
    // The same for a text that looks like anything: a bare letter, a word with a number.
    for (const text of ["R", "R1", "ok", "vedr. #1 alle ok"]) {
      const incoming = messageIn({ counterpartyId: HANS, text, at: at(1) });
      const withIncoming = buildTimeline([...walkthrough.entries, incoming]);
      expect(rowFor(withIncoming, incoming.id).kind).toBe("entry");
      expect(messageRow(withIncoming, W.order1).history).toHaveLength(2);
      expect(messageRow(withIncoming, W.order1).status).toBe("delivered");
    }
  });

  it("a correction never changes the original entry; the row reads the correction's text as its current one (P3-02)", () => {
    const noteRow = rowFor(rows, W.note);
    expect(noteRow.kind).toBe("entry");
    expect(noteRow.entry.text).toBe("Ringede til forsyningen, kø, ingen svar");
    if (noteRow.kind === "entry") {
      expect(noteRow.corrections.map((c) => c.id)).toEqual([W.noteCorrection]);
      expect(currentText(noteRow.entry, noteRow.corrections)).toBe(
        "Det var kommunens vagt, ikke forsyningen",
      );
      expect(textVersions(noteRow.entry, noteRow.corrections).map((v) => v.id)).toEqual([
        W.note,
        W.noteCorrection,
      ]);
    }
    expect(entry(W.note).text).toBe("Ringede til forsyningen, kø, ingen svar");
  });

  it("incoming rows carry nothing: no corrections, no answers yet", () => {
    const row = rowFor(rows, W.freeTextIn);
    expect(row.kind).toBe("entry");
    if (row.kind === "entry") {
      expect(row.corrections).toEqual([]);
      expect(row.answeredBy).toEqual([]);
    }
    expect(messageRow(rows, W.order1).answers).toBeNull();
    expect(messageRow(rows, W.courier2).answers).toBeNull();
  });

  it("a journal with a stored pending status change renders identically to one without it", () => {
    const withoutPending = walkthrough.entries.filter((e) => e.newStatus !== "pending");
    expect(withoutPending).toHaveLength(walkthrough.entries.length - 1);
    expect(buildTimeline(walkthrough.entries)).toEqual(buildTimeline(withoutPending));
    expect(undeliveredItems(walkthrough.entries)).toEqual(undeliveredItems(withoutPending));
  });

  it("a status change whose message is not in the list is not a row", () => {
    const orphan = statusChange({
      refersTo: "01JB8ZK3QX9V2M4N6P8R0T2X00",
      to: "sent",
      at: "2026-10-28T22:00:00Z",
    });
    const withOrphan = buildTimeline([...walkthrough.entries, orphan]);
    expect(withOrphan.map((row) => row.id)).toEqual(rows.map((row) => row.id));
    expect(findRow(withOrphan, orphan.id)).toBeUndefined();
  });

  it("a radio message with no status change is pending, with a pending strip and no history", () => {
    const only = buildTimeline([entry(W.order1)]);
    const view = messageRow(only, W.order1);
    expect(view.status).toBe("pending");
    expect(view.strip).toEqual([{ kind: "pending", at: null, attempt: null, text: null }]);
    expect(view.history).toEqual([]);
  });

  it("a correction of a transition shows under that transition in the history", () => {
    const correction: JournalEntry = {
      ...entry(W.noteCorrection),
      id: "01JB8ZK3QX9V2M4N6P8R0T2X07",
      deviceSeq: 14,
      refersTo: W.order1Sent,
      text: "Sendt til den forkerte radio",
    };
    const view = messageRow(buildTimeline([...walkthrough.entries, correction]), W.order1);
    expect(view.history[0]?.corrections.map((c) => c.id)).toEqual([correction.id]);
    expect(view.corrections).toEqual([]);
    expect(findRow(buildTimeline([...walkthrough.entries, correction]), correction.id)?.id).toBe(
      W.order1,
    );
  });
});

describe("a message by phone, courier or verbal is a plain record (P3-07)", () => {
  const byPhone = plainOut({
    counterpartyId: HANS,
    text: "Ringede: kør til nr 4",
    at: at(1),
    transport: "phone",
  });

  it("is a message row with null status, no strip, no history, and never an undelivered item", () => {
    const rows = buildTimeline([...walkthrough.entries, byPhone]);
    const view = messageRow(rows, byPhone.id);
    expect(view).toMatchObject({ status: null, strip: [], history: [], answers: null });
    expect(bodyOf(byPhone)).toBe("Ringede: kør til nr 4");
    expect(isDrillText(byPhone)).toBe(false);
    expect(undeliveredItems([...walkthrough.entries, byPhone]).get(HANS)).toBeUndefined();
    // The walkthrough's courier record likewise: no undelivered item for Hans at all.
    expect(undeliveredItems(walkthrough.entries)).toEqual(new Map());
  });

  it("a status change referring to it is not its history and not a row; a note referring to it is a plain row", () => {
    // The store never writes either (appendStatusChange refuses); were one in the data, it
    // is ignored like a stray status change on a point.
    const stray = statusChange({ refersTo: byPhone.id, to: "sent", at: at(2) });
    const resend = note({ text: "ringede igen", at: at(3), refersTo: byPhone.id });
    const rows = buildTimeline([...walkthrough.entries, byPhone, stray, resend]);
    expect(messageRow(rows, byPhone.id)).toMatchObject({ status: null, strip: [], history: [] });
    expect(findRow(rows, stray.id)).toBeUndefined();
    expect(rowFor(rows, resend.id).kind).toBe("entry");
    expect(undeliveredItems([...walkthrough.entries, byPhone, stray])).toEqual(new Map());
  });

  it("a reply by phone links to the incoming message like a radio reply", () => {
    const reply = plainOut({
      counterpartyId: HANS,
      text: "Pumpe på vej",
      at: at(5),
      transport: "phone",
      refersTo: W.freeTextIn,
    });
    const rows = buildTimeline([...walkthrough.entries, reply]);
    expect(messageRow(rows, reply.id).answers?.id).toBe(W.freeTextIn);
    const incoming = rowFor(rows, W.freeTextIn);
    expect(incoming.kind === "entry" && incoming.answeredBy.map((e) => e.id)).toEqual([reply.id]);
  });

  it("the walkthrough's point sits on its courier record: the glyph on the row, closed with its reason", () => {
    const views = pointsFor(walkthrough.entries);
    expect(views).toHaveLength(1);
    expect(pointOf(views, W.courier2)).toMatchObject({
      title: "Peter med pumpe til nr 4 — tilbage?",
      state: "closed",
      closedAt: "2026-10-28T19:40:00Z",
      reason: "Peter tilbage 19:40, pumpen afleveret",
    });
    expect(pointOf(views, W.courier2)?.origin?.id).toBe(W.courier2);
  });
});

describe("the current text of a corrected entry (P3-02)", () => {
  const noteEntry = entry(W.note);
  const first = entry(W.noteCorrection);
  // A second correction minted later (a higher ULID) but stamped earlier: a clock set back.
  const second: JournalEntry = {
    ...first,
    id: "01JB8ZK3QX9V2M4N6P8R0T2W99",
    deviceSeq: 14,
    timestamp: "2026-10-28T19:30:00Z",
    text: "Det var kommunens vagt",
  };

  it("is the entry's own text, with no versions, when it was never corrected", () => {
    expect(currentText(noteEntry, [])).toBe("Ringede til forsyningen, kø, ingen svar");
    expect(textVersions(noteEntry, [])).toEqual([]);
    expect(currentText({ ...noteEntry, text: undefined }, [])).toBe("");
  });

  it("picks the latest correction by ULID, not by timestamp or list order", () => {
    expect(currentText(noteEntry, [first, second])).toBe("Det var kommunens vagt");
    expect(currentText(noteEntry, [second, first])).toBe("Det var kommunens vagt");
    expect(textVersions(noteEntry, [second, first]).map((v) => v.id)).toEqual([
      W.note,
      W.noteCorrection,
      second.id,
    ]);
  });

  it("correctionsByTarget files every correction under the entry it refers to", () => {
    const map = correctionsByTarget([...walkthrough.entries, second]);
    expect([...map.keys()]).toEqual([W.note]);
    expect(map.get(W.note)?.map((c) => c.id)).toEqual([W.noteCorrection, second.id]);
    expect(correctionsByTarget([noteEntry])).toEqual(new Map());
  });

  it("splits a radio message's text into the fixed drill prefix and the body; nothing else is a prefix", () => {
    const order = entry(W.order1);
    expect(splitPrefix(order, "Meld status")).toEqual({ prefix: "", body: "Meld status" });
    expect(splitPrefix(order, "ØVELSE Meld status")).toEqual({
      prefix: "ØVELSE ",
      body: "Meld status",
    });
    // A text that happens to start with a number or a word is the text: nothing is fixed.
    expect(splitPrefix(order, "#2 Meld status")).toEqual({ prefix: "", body: "#2 Meld status" });
    expect(splitPrefix(order, "ØVELSE: Meld status")).toEqual({
      prefix: "",
      body: "ØVELSE: Meld status",
    });
    // Only a radio message has the prefix: a note or a record by hand keeps its text whole.
    expect(splitPrefix(noteEntry, "ØVELSE x")).toEqual({ prefix: "", body: "ØVELSE x" });
    expect(splitPrefix(entry(W.courier2), "ØVELSE x")).toEqual({ prefix: "", body: "ØVELSE x" });
  });

  it("a timeline built live after a correction reads the new text and keeps the row where it was", () => {
    const corrected = buildTimeline([...walkthrough.entries, second]);
    expect(corrected.map((row) => row.id)).toEqual(
      buildTimeline(walkthrough.entries).map((r) => r.id),
    );
    const noteRow = rowFor(corrected, W.note);
    expect(noteRow.kind === "entry" && currentText(noteRow.entry, noteRow.corrections)).toBe(
      "Det var kommunens vagt",
    );
    expect(findRow(corrected, second.id)?.id).toBe(W.note);
  });

  it("an undelivered item carries the message's corrected text", () => {
    const order = messageOut({
      counterpartyId: HANS,
      text: "Pumpe til Nørregade 4",
      at: "2026-10-28T19:50:00Z",
    });
    const correction: JournalEntry = {
      ...first,
      id: "01JB8ZK3QX9V2M4N6P8R0T2W97",
      deviceSeq: 15,
      refersTo: order.id,
      text: "Pumpe til Nørregade 4, afleveres til Hans",
    };
    expect(
      undeliveredItems([...walkthrough.entries, order])
        .get(HANS)
        ?.map((item) => item.text),
    ).toEqual([order.text]);
    expect(
      undeliveredItems([...walkthrough.entries, order, correction])
        .get(HANS)
        ?.map((item) => item.text),
    ).toEqual(["Pumpe til Nørregade 4, afleveres til Hans"]);
  });
});

describe("reply from the row (P1-02): the link both ways", () => {
  // The walkthrough's free-text reply, answered from its row: a message to Hans with
  // refersTo = it.
  const reply = messageOut({
    counterpartyId: HANS,
    text: "Pumpe på vej til nr 4",
    at: "2026-10-28T19:07:00Z",
    refersTo: W.freeTextIn,
  });

  it("the reply row says which incoming message it answers; the incoming row says it is answered", () => {
    const rows = buildTimeline([...walkthrough.entries, reply]);
    expect(rows.map((row) => row.id)).toEqual([
      W.incidentClosed,
      W.taggedIn,
      W.courier2,
      reply.id,
      W.note,
      W.freeTextIn,
      W.order1,
    ]);
    const view = messageRow(rows, reply.id);
    expect(view.answers?.id).toBe(W.freeTextIn);
    expect(view.answers?.text).toBe("Alle ok, kælder i nr 4 har vand");
    // The reply is an ordinary message otherwise: pending, no history, its own undelivered
    // item.
    expect(view.status).toBe("pending");
    expect(view.history).toEqual([]);
    const incoming = rowFor(rows, W.freeTextIn);
    if (incoming.kind !== "entry") {
      throw new Error("expected an entry row");
    }
    expect(incoming.answeredBy.map((e) => e.id)).toEqual([reply.id]);
    // Both ends are found by findRow, so each mark can scroll to the other.
    expect(findRow(rows, W.freeTextIn)?.id).toBe(W.freeTextIn);
    expect(findRow(rows, reply.id)?.id).toBe(reply.id);
    // The other message is unaffected.
    expect(messageRow(rows, W.order1).answers).toBeNull();
  });

  it("two answers to one incoming message are both listed, oldest first", () => {
    const second = plainOut({
      counterpartyId: HANS,
      text: "Peter er der om 10 min",
      at: "2026-10-28T19:12:00Z",
      refersTo: W.freeTextIn,
      transport: "courier",
    });
    const rows = buildTimeline([second, ...walkthrough.entries, reply]);
    const incoming = rowFor(rows, W.freeTextIn);
    expect(incoming.kind === "entry" && incoming.answeredBy.map((e) => e.id)).toEqual([
      reply.id,
      second.id,
    ]);
    expect(messageRow(rows, second.id).answers?.id).toBe(W.freeTextIn);
  });

  it("a refersTo that is not a message_in in the list is no link", () => {
    // Refers to a note: not an answer. Refers to an entry outside the list: nothing to show.
    const toNote = messageOut({
      counterpartyId: HANS,
      text: "x",
      at: at(1),
      refersTo: W.note,
    });
    const toNowhere = messageOut({
      counterpartyId: HANS,
      text: "y",
      at: at(2),
      refersTo: "01JB8ZK3QX9V2M4N6P8R0T2X00",
    });
    const rows = buildTimeline([...walkthrough.entries, toNote, toNowhere]);
    expect(messageRow(rows, toNote.id).answers).toBeNull();
    expect(messageRow(rows, toNowhere.id).answers).toBeNull();
    const noteRow = rowFor(rows, W.note);
    expect(noteRow.kind === "entry" && noteRow.answeredBy).toEqual([]);
    // The note's correction is still its correction; nothing else moved.
    expect(noteRow.kind === "entry" && noteRow.corrections.map((c) => c.id)).toEqual([
      W.noteCorrection,
    ]);
  });

  it("a reply inside a batch is still a batch recipient; its view carries the link", () => {
    const BATCH = "01JB8ZK3QX9V2M4N6P8R0T2X11";
    const inBatch = messageOut({
      counterpartyId: HANS,
      text: "Meld status",
      at: at(1),
      batchId: BATCH,
      refersTo: W.freeTextIn,
    });
    const other = messageOut({
      counterpartyId: "01JB8ZK3QX9V2M4N6P8R0T2W70",
      text: "Meld status",
      at: at(1, 1),
      batchId: BATCH,
    });
    const rows = buildTimeline([...walkthrough.entries, inBatch, other]);
    const batch = rowFor(rows, BATCH);
    if (batch.kind !== "batch") {
      throw new Error("expected a batch row");
    }
    expect(batch.messages.map((view) => view.answers?.id ?? null)).toEqual([W.freeTextIn, null]);
    const incoming = rowFor(rows, W.freeTextIn);
    expect(incoming.kind === "entry" && incoming.answeredBy.map((e) => e.id)).toEqual([inBatch.id]);
    expect(findRow(rows, inBatch.id)?.id).toBe(BATCH);
  });
});

describe("the status strip", () => {
  const message = messageOut({ counterpartyId: HANS, text: "Meld status", at: at(1) });

  it("shows the latest resend attempt on waiting, and every attempt in the history", () => {
    const chain = [
      statusChange({ refersTo: message.id, to: "sent", at: at(1, 2) }),
      statusChange({ refersTo: message.id, to: "sent", at: at(1, 20), text: "attempt 2/3" }),
      statusChange({ refersTo: message.id, to: "sent", at: at(1, 38), text: "attempt 3/3" }),
    ];
    const view = messageRow(buildTimeline([message, ...chain]), message.id);
    expect(view.status).toBe("sent");
    expect(strip(view)).toEqual([`sent ${at(1, 2)}`, "waiting attempt 3/3"]);
    expect(view.history).toHaveLength(3);
    // After the first attempt alone: waiting, with no attempt text.
    expect(statusStrip(chain.slice(0, 1))).toEqual([
      { kind: "sent", at: at(1, 2), attempt: null, text: null },
      { kind: "waiting", at: null, attempt: null, text: null },
    ]);
    // Every item carries its transition's text, for the status column's tooltips (P3-03).
    expect(statusStrip(chain).map((item) => item.text)).toEqual([null, null]);
    const givenUp = statusStrip([
      ...chain,
      statusChange({ refersTo: message.id, to: "given_up", at: at(2), text: "no ack" }),
    ]);
    expect(givenUp.map((item) => [item.kind, item.text])).toEqual([
      ["sent", null],
      ["given_up", "no ack"],
    ]);
  });

  it("delivered ends the strip: sent · delivered, nothing waited for", () => {
    const chain = [
      statusChange({ refersTo: message.id, to: "sent", at: at(1, 2) }),
      statusChange({
        refersTo: message.id,
        to: "delivered",
        at: at(1, 9),
        text: "round trip 800 ms",
      }),
    ];
    const view = messageRow(buildTimeline([message, ...chain]), message.id);
    expect(view.status).toBe("delivered");
    expect(strip(view)).toEqual([`sent ${at(1, 2)}`, `delivered ${at(1, 9)}`]);
    expect(view.strip.some((item) => item.kind === "waiting")).toBe(false);
  });

  it("given up after the attempts: sent · given up", () => {
    const chain = [
      statusChange({ refersTo: message.id, to: "sent", at: at(1, 2) }),
      statusChange({ refersTo: message.id, to: "sent", at: at(1, 20), text: "attempt 2/2" }),
      statusChange({ refersTo: message.id, to: "given_up", at: at(1, 40), text: "no ack" }),
    ];
    expect(strip(messageRow(buildTimeline([message, ...chain]), message.id))).toEqual([
      `sent ${at(1, 2)}`,
      `given_up ${at(1, 40)}`,
    ]);
  });

  it("given up with no radio: given up alone", () => {
    const chain = [
      statusChange({ refersTo: message.id, to: "given_up", at: at(1, 1), text: "no radio" }),
    ];
    expect(strip(messageRow(buildTimeline([message, ...chain]), message.id))).toEqual([
      `given_up ${at(1, 1)}`,
    ]);
  });

  it("a manual retry after given up starts the strip afresh; the history keeps everything", () => {
    const chain = [
      statusChange({ refersTo: message.id, to: "sent", at: at(1, 2) }),
      statusChange({ refersTo: message.id, to: "given_up", at: at(1, 40) }),
      statusChange({ refersTo: message.id, to: "sent", at: at(5) }),
      statusChange({ refersTo: message.id, to: "delivered", at: at(5, 3) }),
    ];
    expect(currentRun(chain).map((c) => c.newStatus)).toEqual(["sent", "delivered"]);
    const view = messageRow(buildTimeline([message, ...chain]), message.id);
    expect(strip(view)).toEqual([`sent ${at(5)}`, `delivered ${at(5, 3)}`]);
    expect(view.history).toHaveLength(4);
  });

  it("a resend note from before P1-01 is history, not a row", () => {
    const resend = note({ text: "resend, attempt 2/3", at: at(1, 20), refersTo: message.id });
    const plain = note({ text: "Ringede til Hans", at: at(2) });
    const rows = buildTimeline([message, resend, plain]);
    expect(rows.map((row) => row.id)).toEqual([plain.id, message.id]);
    const view = messageRow(rows, message.id);
    expect(view.history.map((item) => item.entry.id)).toEqual([resend.id]);
    // The note is not a status change: the strip ignores it.
    expect(view.strip).toEqual([{ kind: "pending", at: null, attempt: null, text: null }]);
  });

  it("the body is the text as typed; only the drill prefix is taken off", () => {
    expect(bodyOf(message)).toBe("Meld status");
    expect(bodyOf({ ...message, text: "#3 Meld status" })).toBe("#3 Meld status");
    expect(bodyOf({ ...message, text: "ØVELSE Meld status" })).toBe("Meld status");
  });

  it("a drill's text is read as such: the body is without 'ØVELSE ' and the batch row says drill (P1-05)", () => {
    const drilled = { ...message, text: "ØVELSE Meld status" };
    expect(bodyOf(drilled)).toBe("Meld status");
    expect(isDrillText(drilled)).toBe(true);
    expect(isDrillText(message)).toBe(false);
    // The prefix has to be exact: a word after it is not the prefix.
    expect(isDrillText({ ...message, text: "ØVELSE: Meld status" })).toBe(false);
    expect(bodyOf({ ...message, text: "ØVELSE: Meld status" })).toBe("ØVELSE: Meld status");
    // Only a radio message carries it: a record by hand that starts with the word is a text.
    expect(isDrillText({ ...message, transport: "courier", text: "ØVELSE Meld status" })).toBe(
      false,
    );

    const BATCH = "01JB8ZK3QX9V2M4N6P8R0T2X11";
    const drillBatch = [HANS, id(950)].map((counterpartyId, i) =>
      messageOut({
        counterpartyId,
        text: "ØVELSE Meld status",
        at: at(20, i),
        batchId: BATCH,
      }),
    );
    const realBatch = [HANS, id(951)].map((counterpartyId, i) =>
      messageOut({
        counterpartyId,
        text: "Meld status",
        at: at(21, i),
        batchId: id(960),
      }),
    );
    const rows = buildTimeline([...drillBatch, ...realBatch]);
    const drillRow = rows.find((row) => row.id === BATCH);
    const realRow = rows.find((row) => row.id === id(960));
    expect(drillRow?.kind === "batch" && { body: drillRow.body, drill: drillRow.drill }).toEqual({
      body: "Meld status",
      drill: true,
    });
    expect(realRow?.kind === "batch" && { body: realRow.body, drill: realRow.drill }).toEqual({
      body: "Meld status",
      drill: false,
    });
  });
});

describe("send-to-all as one row (P1-01)", () => {
  const BATCH = "01JB8ZK3QX9V2M4N6P8R0T2X10";
  const recipients = Array.from({ length: 25 }, (_, i) => id(900 + i));
  const messages = recipients.map((counterpartyId, i) =>
    messageOut({ counterpartyId, text: "Meld status", at: at(10, i), batchId: BATCH }),
  );
  // 25 sent; 23 delivered; 1 given up after sent; 1 still waiting.
  const chain: JournalEntry[] = [];
  messages.forEach((message, i) => {
    chain.push(statusChange({ refersTo: message.id, to: "sent", at: at(11, i) }));
    if (i < 23) {
      chain.push(statusChange({ refersTo: message.id, to: "delivered", at: at(12, i) }));
    }
    if (i === 23) {
      chain.push(
        statusChange({ refersTo: message.id, to: "given_up", at: at(14), text: "no ack" }),
      );
    }
  });
  const single = messageOut({ counterpartyId: HANS, text: "alene", at: at(20) });
  const entries = [...messages, ...chain, single];

  it("renders the 25 messages as one row with the counters and the slowest state", () => {
    const rows = buildTimeline([...entries].reverse());
    expect(rows.map((row) => row.kind)).toEqual(["message", "batch"]);
    const batch = rows[1];
    if (batch?.kind !== "batch") {
      throw new Error("expected a batch row");
    }
    expect(batch.id).toBe(BATCH);
    expect(batch.entry.id).toBe(messages[0]?.id);
    expect(batch.body).toBe("Meld status");
    expect(batch.counters).toEqual({ total: 25, pending: 0, sent: 25, delivered: 23, givenUp: 1 });
    expect(batch.status).toBe("given_up");
    // Expanding lists every recipient's own row with its own strip, in storage order.
    expect(batch.messages.map((view) => view.entry.counterpartyId)).toEqual(recipients);
    expect(strip(batch.messages[0] as MessageView)).toEqual([
      `sent ${at(11, 0)}`,
      `delivered ${at(12, 0)}`,
    ]);
    expect(strip(batch.messages[23] as MessageView)).toEqual([
      `sent ${at(11, 23)}`,
      `given_up ${at(14)}`,
    ]);
    expect(strip(batch.messages[24] as MessageView)).toEqual([`sent ${at(11, 24)}`, "waiting"]);
    // The single send is its own row.
    expect(rows[0]?.id).toBe(single.id);
  });

  it("a late ack updates the counters live", () => {
    const waiting = messages[24] as JournalEntry;
    const ack = statusChange({ refersTo: waiting.id, to: "delivered", at: at(30) });
    const rows = buildTimeline([...entries, ack]);
    const batch = rows.find((row) => row.kind === "batch");
    if (batch?.kind !== "batch") {
      throw new Error("expected a batch row");
    }
    expect(batch.counters.delivered).toBe(24);
    expect(batch.counters.sent).toBe(25);
    expect(batch.status).toBe("given_up");
    expect(strip(batch.messages[24] as MessageView)).toEqual([
      `sent ${at(11, 24)}`,
      `delivered ${at(30)}`,
    ]);
  });

  it("the slowest state is given up when any has given up, else the least advanced status; delivered when every recipient is there", () => {
    const views = (statuses: Status[]): MessageView[] =>
      statuses.map((status) => ({
        entry: single,
        status,
        strip: [],
        history: [],
        corrections: [],
        answers: null,
      }));
    expect(slowestStatus(views(["delivered", "delivered"]))).toBe("delivered");
    expect(slowestStatus(views(["delivered", "sent", "delivered"]))).toBe("sent");
    expect(slowestStatus(views(["delivered", "pending"]))).toBe("pending");
    expect(slowestStatus(views(["pending", "given_up", "delivered"]))).toBe("given_up");
    expect(slowestStatus([])).toBe("delivered");
  });

  it("counts what each recipient reached in its current run", () => {
    const fresh = messageOut({ counterpartyId: HANS, text: "x", at: at(1) });
    const views = buildTimeline([
      fresh,
      ...messages.slice(0, 2),
      statusChange({
        refersTo: messages[0]?.id ?? "",
        to: "given_up",
        at: at(2),
        text: "no radio",
      }),
    ]);
    const batch = views.find((row) => row.kind === "batch");
    if (batch?.kind !== "batch") {
      throw new Error("expected a batch row");
    }
    // One given up before any sent, one pending.
    expect(batchCounters(batch.messages)).toEqual({
      total: 2,
      pending: 1,
      sent: 0,
      delivered: 0,
      givenUp: 1,
    });
  });

  it("the batch row is positioned by its first message, newest first among the rows", () => {
    const before = note({ text: "før", at: at(9) });
    const between = note({ text: "midt i", at: at(10, 5) });
    const after = note({ text: "efter", at: at(15) });
    const rows = buildTimeline([...messages, before, between, after]);
    expect(rows.map((row) => row.id)).toEqual([after.id, between.id, BATCH, before.id]);
  });

  it("findRow finds a recipient's message inside its batch", () => {
    const rows = buildTimeline(entries);
    expect(findRow(rows, messages[7]?.id ?? "")?.id).toBe(BATCH);
    expect(findRow(rows, chain[0]?.id ?? "")?.id).toBe(BATCH);
    expect(findRow(rows, single.id)?.id).toBe(single.id);
    expect(findRow(rows, "01JB8ZK3QX9V2M4N6P8R0T2X99")).toBeUndefined();
  });

  it("counts the rows the operator has not seen since scrolling down", () => {
    const rows = buildTimeline(entries);
    const seen = new Set(rows.map((row) => row.id));
    expect(countNewRows(rows, seen)).toBe(0);
    const later = buildTimeline([...entries, note({ text: "ny", at: at(40) })]);
    expect(countNewRows(later, seen)).toBe(1);
    expect(countNewRows(later, new Set())).toBe(3);
  });
});

describe("undelivered messages per register entry (P4-00)", () => {
  // The walkthrough plus one radio message to Hans, sent, the receipt still out: the one
  // undelivered item.
  const order2 = messageOut({ counterpartyId: HANS, text: "Kør til nr 4", at: at(10) });
  const order2Sent = statusChange({ refersTo: order2.id, to: "sent", at: at(10, 2) });
  const withOrder2 = [...walkthrough.entries, order2, order2Sent];

  it("the statuses: pending, sent and given up are undelivered; the handover's waiting list is pending and sent", () => {
    expect([...UNDELIVERED_STATUSES]).toEqual(["pending", "sent", "given_up"]);
    expect([...WAITING_STATUSES]).toEqual(["pending", "sent"]);
  });

  it("lists pending and sent radio messages; flags given up; hides delivered; never a message by hand (P3-07)", () => {
    // The walkthrough alone: the order is delivered (the end of the chain) and the courier
    // record has no status.
    expect(undeliveredItems(walkthrough.entries)).toEqual(new Map());
    const hans = undeliveredItems(withOrder2).get(HANS) ?? [];
    expect(hans.map((item) => item.message.id)).toEqual([order2.id]);
    expect(hans[0]).toMatchObject({ status: "sent", givenUp: false });
  });

  it("an undelivered item carries the message's strip, the one the timeline shows (P3-03)", () => {
    const item = undeliveredItems(withOrder2).get(HANS)?.[0];
    expect(item?.strip).toEqual(messageRow(buildTimeline(withOrder2), order2.id).strip);
    expect(item?.strip.map((entry) => [entry.kind, entry.text])).toEqual([
      ["sent", null],
      ["waiting", null],
    ]);
    const fresh = messageOut({ counterpartyId: HANS, text: "x", at: at(50) });
    expect(undeliveredItems([...walkthrough.entries, fresh]).get(HANS)?.[0]?.strip).toEqual([
      { kind: "pending", at: null, attempt: null, text: null },
    ]);
  });

  it("is derived live: the delivery receipt removes the item without anything else changing", () => {
    const delivered = statusChange({
      refersTo: order2.id,
      to: "delivered",
      at: "2026-10-28T20:10:09Z",
      text: "round trip 800 ms",
    });
    expect(undeliveredItems(withOrder2).get(HANS)).toHaveLength(1);
    expect(undeliveredItems([...withOrder2, delivered]).get(HANS)).toBeUndefined();
    expect(undeliveredItems([...withOrder2, delivered])).toEqual(new Map());
    const timeline = buildTimeline([...withOrder2, delivered]);
    expect(messageRow(timeline, order2.id).status).toBe("delivered");
    // An incoming message from Hans, whatever it says, changes nothing here.
    const incoming = messageIn({ counterpartyId: HANS, text: "R2", at: at(11) });
    expect(undeliveredItems([...withOrder2, incoming]).get(HANS)).toHaveLength(1);
  });

  it("flags a given-up message instead of hiding it, and a retry puts it back among the waiting", () => {
    const givenUp = statusChange({
      refersTo: order2.id,
      to: "given_up",
      at: "2026-10-28T21:30:00Z",
      text: "no ack after 3 attempts",
    });
    const flagged = undeliveredItems([...withOrder2, givenUp]).get(HANS) ?? [];
    expect(flagged).toHaveLength(1);
    expect(flagged[0]).toMatchObject({ status: "given_up", givenUp: true });

    const retried = statusChange({ refersTo: order2.id, to: "sent", at: "2026-10-28T21:35:00Z" });
    const waiting = undeliveredItems([...withOrder2, givenUp, retried]).get(HANS) ?? [];
    expect(waiting[0]).toMatchObject({ status: "sent", givenUp: false });
  });

  it("groups by recipient, oldest first within a group, the groups by their oldest item: the one that has waited longest on top", () => {
    const peter = "01JB8ZK3QX9V2M4N6P8R0T2W70";
    const toPeter = messageOut({
      counterpartyId: peter,
      text: "Meld status",
      at: "2026-10-28T19:20:00Z",
    });
    const toHansLater = messageOut({
      counterpartyId: HANS,
      text: "Nyt",
      at: "2026-10-28T20:50:00Z",
    });
    const groups = undeliveredItems([...withOrder2, toPeter, toHansLater]);
    // Peter's message (19:20) has waited longest, so his group comes first; within Hans's
    // group the older message first.
    expect([...groups.keys()]).toEqual([peter, HANS]);
    expect(groups.get(HANS)?.map((item) => item.message.id)).toEqual([order2.id, toHansLater.id]);
    expect(groups.get(peter)?.[0]?.status).toBe("pending");
    // The group's position follows its oldest item, not its newest: an older message to Hans
    // puts his group first.
    const toHansEarlier = messageOut({
      counterpartyId: HANS,
      text: "Ældst",
      at: "2026-10-28T19:10:00Z",
    });
    expect([...undeliveredItems([...withOrder2, toPeter, toHansEarlier]).keys()]).toEqual([
      HANS,
      peter,
    ]);
  });
});

describe("points (P3-05)", () => {
  // The walkthrough — which carries one point of its own, on the courier record, closed
  // 19:40 (P3-07) — plus two points: one on the free-text reply, open; one on the note,
  // closed with a reason.
  const COURIER_POINT = "Peter med pumpe til nr 4 — tilbage?";
  const onReply = point({
    refersTo: W.freeTextIn,
    text: "Kælder i nr 4: pumpe",
    at: "2026-10-28T19:06:30Z",
  });
  const onNote = point({
    refersTo: W.note,
    text: "Ring til forsyningen igen",
    at: "2026-10-28T19:07:00Z",
  });
  const closed = statusChange({
    refersTo: onNote.id,
    to: "closed",
    at: "2026-10-28T19:45:00Z",
    text: "Kommunens vagt ringede",
    operator: "Anne",
  });
  const entries = [...walkthrough.entries, onNote, closed, onReply];

  it("pointsFor: every point oldest first with its origin, state, times and reason", () => {
    const views = pointsFor([...entries].reverse());
    expect(views.map((view) => view.point.id)).toEqual([onReply.id, onNote.id, W.courier2Point]);
    expect(views[2]).toMatchObject({
      title: COURIER_POINT,
      state: "closed",
      openedAt: "2026-10-28T19:10:00Z",
      closedAt: "2026-10-28T19:40:00Z",
      closedBy: "Thomas",
      reason: "Peter tilbage 19:40, pumpen afleveret",
      changedAt: "2026-10-28T19:40:00Z",
    });
    expect(views[2]?.origin?.id).toBe(W.courier2);
    expect(views[0]).toMatchObject({
      title: "Kælder i nr 4: pumpe",
      state: "open",
      openedAt: "2026-10-28T19:06:30Z",
      closedAt: null,
      closedBy: null,
      reason: null,
      changedAt: "2026-10-28T19:06:30Z",
    });
    expect(views[0]?.origin?.id).toBe(W.freeTextIn);
    expect(views[1]).toMatchObject({
      title: "Ring til forsyningen igen",
      state: "closed",
      openedAt: "2026-10-28T19:07:00Z",
      closedAt: "2026-10-28T19:45:00Z",
      closedBy: "Anne",
      reason: "Kommunens vagt ringede",
      changedAt: "2026-10-28T19:45:00Z",
    });
    expect(views[1]?.origin?.id).toBe(W.note);
  });

  it("pointOf finds the point of an origin entry; an entry without one has none", () => {
    const views = pointsFor(entries);
    expect(pointOf(views, W.note)?.point.id).toBe(onNote.id);
    expect(pointOf(views, W.freeTextIn)?.point.id).toBe(onReply.id);
    expect(pointOf(views, W.courier2)?.point.id).toBe(W.courier2Point);
    expect(pointOf(views, W.order1)).toBeUndefined();
    expect(pointOf(views, onNote.id)).toBeUndefined();
  });

  it("open points oldest first, closed points newest closed first", () => {
    const another = point({ refersTo: W.order1, text: "Følg op på ordren", at: at(5) });
    const anotherClosed = statusChange({
      refersTo: another.id,
      to: "closed",
      at: at(20),
      text: "Hans meldte ok",
    });
    const views = pointsFor([...entries, another, anotherClosed]);
    expect(openPoints(views).map((view) => view.title)).toEqual(["Kælder i nr 4: pumpe"]);
    expect(closedPoints(views).map((view) => view.title)).toEqual([
      "Følg op på ordren",
      "Ring til forsyningen igen",
      COURIER_POINT,
    ]);
  });

  it("is derived live: reopened makes the point open again from the reopening's time; a later close wins", () => {
    const reopened = statusChange({
      refersTo: onNote.id,
      to: "reopened",
      at: "2026-10-28T19:50:00Z",
      operator: "Bo",
    });
    const views = pointsFor([...entries, reopened]);
    expect(pointOf(views, W.note)).toMatchObject({
      state: "open",
      openedAt: "2026-10-28T19:50:00Z",
      closedAt: null,
      reason: null,
      changedAt: "2026-10-28T19:50:00Z",
    });
    const closedAgain = statusChange({
      refersTo: onNote.id,
      to: "closed",
      at: "2026-10-28T19:55:00Z",
      text: "ok nu",
    });
    expect(pointOf(pointsFor([...entries, reopened, closedAgain]), W.note)).toMatchObject({
      state: "closed",
      reason: "ok nu",
      closedAt: "2026-10-28T19:55:00Z",
    });
    // A status change of another kind referring to a point is not read.
    const stray = statusChange({ refersTo: onReply.id, to: "sent", at: at(30) });
    expect(pointOf(pointsFor([...entries, stray]), W.freeTextIn)?.state).toBe("open");
  });

  it("a corrected title reads its correction", () => {
    const correction: JournalEntry = {
      ...note({ text: "Ring til kommunens vagt igen", at: at(40) }),
      type: "correction",
      refersTo: onNote.id,
    };
    expect(pointOf(pointsFor([...entries, correction]), W.note)?.title).toBe(
      "Ring til kommunens vagt igen",
    );
  });

  it("a point and its status changes are never rows of the timeline, and nothing else moves", () => {
    const rows = buildTimeline(entries);
    expect(rows.map((row) => row.id)).toEqual(
      buildTimeline(walkthrough.entries).map((row) => row.id),
    );
    expect(findRow(rows, onNote.id)).toBeUndefined();
    expect(findRow(rows, closed.id)).toBeUndefined();
    expect(findRow(rows, W.note)?.id).toBe(W.note);
    // A point's origin keeps its own corrections and nothing of the point.
    const noteRow = rowFor(rows, W.note);
    expect(noteRow.kind === "entry" && noteRow.corrections.map((c) => c.id)).toEqual([
      W.noteCorrection,
    ]);
    expect(undeliveredItems(entries)).toEqual(undeliveredItems(walkthrough.entries));
  });

  it("the walkthrough's one point is the courier record's, closed; an empty journal has none", () => {
    expect(pointsFor(walkthrough.entries).map((view) => [view.title, view.state])).toEqual([
      [COURIER_POINT, "closed"],
    ]);
    expect(openPoints(pointsFor(walkthrough.entries))).toEqual([]);
    expect(pointsFor([])).toEqual([]);
    expect(pointsFor(walkthrough.entries.filter((e) => e.id !== W.courier2Point))).toEqual([]);
  });
});

describe("last heard from", () => {
  const register: RegisterEntry[] = [
    ...walkthrough.register,
    {
      id: "01JB8ZK3QX9V2M4N6P8R0T2W70",
      publicKey: "a".repeat(64),
      label: "Peter",
      origin: "issued",
      createdAt: "2026-10-28T18:00:00Z",
      createdOnDevice: DEVICE,
      updatedAt: "2026-10-28T18:00:00Z",
    },
    {
      id: "01JB8ZK3QX9V2M4N6P8R0T2W71",
      publicKey: "b".repeat(64),
      label: "radio #3",
      origin: "adhoc",
      createdAt: "2026-10-28T18:00:00Z",
      createdOnDevice: DEVICE,
      updatedAt: "2026-10-28T18:00:00Z",
    },
  ];

  it("is the latest message_in per register entry; outgoing messages do not count", () => {
    const heard = lastHeardFrom(walkthrough.entries);
    // The tagged message of 19:12 (P4-14), not the free-text reply of 19:05.
    expect(heard.get(HANS)).toBe("2026-10-28T19:12:00Z");
    expect(heard.size).toBe(1);
  });

  it("puts the quiet ones on top (deliberately not newest first): never heard first, then the oldest contact", () => {
    const peter = register[1] as RegisterEntry;
    const earlier = messageIn({
      counterpartyId: peter.id,
      text: "er på plads",
      at: "2026-10-28T18:30:00Z",
    });
    const rows = sortedByLastHeard(register, lastHeardFrom([...walkthrough.entries, earlier]));
    expect(rows.map((row) => row.entry.label)).toEqual(["radio #3", "Peter", "Hans"]);
    expect(rows[0]?.at).toBeNull();
    expect(rows[1]?.at).toBe("2026-10-28T18:30:00Z");
  });

  it("moves an entry down as soon as a new message_in arrives", () => {
    const late = messageIn({
      counterpartyId: "01JB8ZK3QX9V2M4N6P8R0T2W71",
      text: "alt vel",
      at: "2026-10-28T21:10:00Z",
    });
    const before = sortedByLastHeard(register, lastHeardFrom(walkthrough.entries));
    expect(before.at(-1)?.entry.label).toBe("Hans");
    const after = sortedByLastHeard(register, lastHeardFrom([...walkthrough.entries, late]));
    expect(after.at(-1)?.entry.label).toBe("radio #3");
    expect(after[0]?.entry.label).toBe("Peter");
  });
});
