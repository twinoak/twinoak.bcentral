// The handover screen's lists (P1-08) against contract/examples/walkthrough.json plus a few
// extra entries: undelivered (still waiting on the radio), given up, unanswered incoming and
// quiet radios, each oldest first; and that they are derived live (a delivery receipt removes
// a message, a reply removes an incoming message, a message from a quiet radio removes it).
// The messages are radio messages only (P3-07): the walkthrough's courier record is in no
// list. Nothing in an incoming text is read (text protocol v2, P4-00).

import { describe, expect, it } from "vitest";
import { loadWalkthrough } from "../test-support/walkthrough.ts";
import {
  buildHandover,
  givenUpOrders,
  messageViews,
  quietRadios,
  unansweredIncoming,
  undeliveredOrders,
} from "./handoverView.ts";
import { handoffReason } from "./handoff.ts";
import { buildTimeline, lastHeardFrom, undeliveredItems, type MessageView } from "./journalView.ts";
import type { JournalEntry, RegisterEntry } from "./types.ts";

const walkthrough = loadWalkthrough();
const INCIDENT = "01JB8ZK3QX9V2M4N6P8R0T2W4Z";
const DEVICE = "01JB8ZK3QX9V2M4N6P8R0T2W4Y";
const HANS = "01JB8ZK3QX9V2M4N6P8R0T2W50";
const PETER = "01JB8ZK3QX9V2M4N6P8R0T2W70";
const RADIO3 = "01JB8ZK3QX9V2M4N6P8R0T2W71";

const W = {
  order1: "01JB8ZK3QX9V2M4N6P8R0T2W51",
  freeTextIn: "01JB8ZK3QX9V2M4N6P8R0T2W57",
  courier2: "01JB8ZK3QX9V2M4N6P8R0T2W59",
  // Hans's message of 19:12, tagged with the courier record's point (P4-14).
  taggedIn: "01JB8ZK3QX9V2M4N6P8R0T2W65",
};

const MINUTE_MS = 60_000;

function id(n: number): string {
  return `01JB8ZK3QX9V2M4N6P8R0T4${n.toString(32).toUpperCase().padStart(3, "0")}`;
}

let seq = 200;

function stamp(
  timestamp: string,
): Pick<
  JournalEntry,
  "id" | "incidentId" | "deviceId" | "deviceSeq" | "timestamp" | "clockTrust" | "operator"
> {
  seq += 1;
  return {
    id: id(seq),
    incidentId: INCIDENT,
    deviceId: DEVICE,
    deviceSeq: seq,
    timestamp,
    clockTrust: "manual",
    operator: "Thomas",
  };
}

function messageOut(options: {
  counterpartyId: string;
  text: string;
  at: string;
  batchId?: string;
  refersTo?: string;
}): JournalEntry {
  return {
    ...stamp(options.at),
    type: "message_out",
    transport: "mesh",
    counterpartyId: options.counterpartyId,
    batchId: options.batchId,
    refersTo: options.refersTo,
    text: options.text,
  };
}

// A message by phone, courier or verbal: a plain record (P3-07).
function plainOut(options: {
  counterpartyId: string;
  text: string;
  at: string;
  transport: "phone" | "courier" | "verbal";
}): JournalEntry {
  return {
    ...stamp(options.at),
    type: "message_out",
    transport: options.transport,
    counterpartyId: options.counterpartyId,
    text: options.text,
  };
}

function statusChange(options: {
  refersTo: string;
  to: JournalEntry["newStatus"];
  at: string;
  text?: string;
}): JournalEntry {
  return {
    ...stamp(options.at),
    type: "status_change",
    refersTo: options.refersTo,
    newStatus: options.to,
    text: options.text,
  };
}

function messageIn(options: {
  counterpartyId: string;
  text: string;
  at: string;
  transport?: JournalEntry["transport"];
}): JournalEntry {
  return {
    ...stamp(options.at),
    type: "message_in",
    transport: options.transport ?? "phone",
    counterpartyId: options.counterpartyId,
    text: options.text,
  };
}

// The walkthrough plus: a message to Hans still pending; one to Peter sent and given up; one
// to Peter sent, the receipt still out; a message from Peter nobody has answered.
const toPeter1 = messageOut({
  counterpartyId: PETER,
  text: "Meld status",
  at: "2026-10-28T19:20:00Z",
});
const toPeter2 = messageOut({
  counterpartyId: PETER,
  text: "Kør til nr 4",
  at: "2026-10-28T19:25:00Z",
});
const fromPeter = messageIn({
  counterpartyId: PETER,
  text: "er fremme ved nr 4",
  at: "2026-10-28T19:30:00Z",
});
const toHans3 = messageOut({
  counterpartyId: HANS,
  text: "Bliv hvor du er",
  at: "2026-10-28T19:50:00Z",
});
const extras: JournalEntry[] = [
  toPeter1,
  statusChange({ refersTo: toPeter1.id, to: "sent", at: "2026-10-28T19:20:05Z" }),
  statusChange({
    refersTo: toPeter1.id,
    to: "given_up",
    at: "2026-10-28T19:21:00Z",
    text: "no ack after 3 attempts",
  }),
  toPeter2,
  statusChange({ refersTo: toPeter2.id, to: "sent", at: "2026-10-28T19:25:04Z" }),
  fromPeter,
  toHans3,
];
// Shuffled: the lists do not depend on the order the entries were read in.
const entries: JournalEntry[] = [
  ...extras.slice(4),
  ...walkthrough.entries,
  ...extras.slice(0, 4),
].reverse();

const register: RegisterEntry[] = [
  ...walkthrough.register,
  {
    id: PETER,
    publicKey: "a".repeat(64),
    label: "Peter",
    origin: "issued",
    createdAt: "2026-10-28T18:00:00Z",
    createdOnDevice: DEVICE,
    updatedAt: "2026-10-28T18:00:00Z",
  },
  {
    id: RADIO3,
    publicKey: "b".repeat(64),
    label: "radio #3",
    origin: "adhoc",
    createdAt: "2026-10-28T18:00:00Z",
    createdOnDevice: DEVICE,
    updatedAt: "2026-10-28T18:00:00Z",
  },
];

describe("the handover lists over the walkthrough plus extras", () => {
  const lists = buildHandover(entries);

  it("undelivered: still waiting on the radio, given up apart, oldest first — Peter's second, Hans's third; the courier record is no order", () => {
    expect(lists.undelivered.map((view) => view.entry.id)).toEqual([toPeter2.id, toHans3.id]);
    expect(lists.undelivered.map((view) => view.status)).toEqual(["sent", "pending"]);
    // The walkthrough's order is delivered and done; Peter's first is given up and not here;
    // the courier record to Hans has no status at all (P3-07).
    expect(lists.undelivered.some((view) => view.entry.id === W.order1)).toBe(false);
    expect(lists.undelivered.some((view) => view.entry.id === toPeter1.id)).toBe(false);
    expect(lists.undelivered.some((view) => view.entry.id === W.courier2)).toBe(false);
    expect(lists.givenUp.some((view) => view.entry.id === W.courier2)).toBe(false);
    // Each item carries the strip the journal shows.
    expect(lists.undelivered[0]?.strip.map((item) => item.kind)).toEqual(["sent", "waiting"]);
    expect(lists.undelivered[1]?.strip.map((item) => item.kind)).toEqual(["pending"]);
  });

  it("a message by phone, courier or verbal is in neither list, whatever refers to it (P3-07)", () => {
    const byPhone = plainOut({
      counterpartyId: PETER,
      text: "Ringede: kør til nr 4",
      at: "2026-10-28T19:27:00Z",
      transport: "phone",
    });
    const views = messageViews(buildTimeline([...entries, byPhone]));
    const view = views.find((candidate) => candidate.entry.id === byPhone.id);
    expect(view?.status).toBeNull();
    expect(view?.strip).toEqual([]);
    expect(undeliveredOrders(views).some((candidate) => candidate.entry.id === byPhone.id)).toBe(
      false,
    );
    expect(givenUpOrders(views).some((candidate) => candidate.entry.id === byPhone.id)).toBe(false);
    // The rule itself: a view without a status is in neither list.
    const nothing = { ...(view as MessageView), status: null };
    expect(undeliveredOrders([nothing])).toEqual([]);
    expect(givenUpOrders([nothing])).toEqual([]);
    // The courier record of the walkthrough, with its point, is neither either.
    const courier = views.find((candidate) => candidate.entry.id === W.courier2);
    expect(courier?.status).toBeNull();
  });

  it("given up: the one that needs a decision, with its strip", () => {
    expect(lists.givenUp.map((view) => view.entry.id)).toEqual([toPeter1.id]);
    expect(lists.givenUp[0]?.strip.map((item) => item.kind)).toEqual(["sent", "given_up"]);
  });

  it("unanswered incoming: no reply, oldest first — the walkthrough's reply, then Peter's", () => {
    expect(lists.unanswered.map((entry) => entry.id)).toEqual([
      W.freeTextIn,
      W.taggedIn,
      fromPeter.id,
    ]);
  });

  it("the delivery receipt removes the message live, and nothing else moves", () => {
    const delivered = statusChange({
      refersTo: toPeter2.id,
      to: "delivered",
      at: "2026-10-28T19:55:00Z",
      text: "round trip 900 ms",
    });
    const after = buildHandover([...entries, delivered]);
    expect(after.undelivered.map((view) => view.entry.id)).toEqual([toHans3.id]);
    expect(after.givenUp.map((view) => view.entry.id)).toEqual(
      lists.givenUp.map((view) => view.entry.id),
    );
    expect(after.unanswered.map((entry) => entry.id)).toEqual(
      lists.unanswered.map((entry) => entry.id),
    );
  });

  it("an incoming message changes no list but the unanswered one: nothing in its text is read", () => {
    for (const text of ["R", "R2", "ok", "modtaget"]) {
      const incoming = messageIn({
        counterpartyId: PETER,
        text,
        at: "2026-10-28T19:56:00Z",
        transport: "mesh",
      });
      const after = buildHandover([...entries, incoming]);
      expect(after.undelivered.map((view) => view.entry.id)).toEqual([toPeter2.id, toHans3.id]);
      expect(after.givenUp.map((view) => view.entry.id)).toEqual([toPeter1.id]);
      expect(after.unanswered.map((entry) => entry.id)).toEqual([
        W.freeTextIn,
        W.taggedIn,
        fromPeter.id,
        incoming.id,
      ]);
      expect(unansweredIncoming([...entries, incoming]).map((entry) => entry.id)).toEqual(
        after.unanswered.map((entry) => entry.id),
      );
    }
  });

  it("a reply removes the incoming item live; the reply itself is a new undelivered message", () => {
    const reply = messageOut({
      counterpartyId: PETER,
      text: "Bliv der",
      at: "2026-10-28T19:56:00Z",
      refersTo: fromPeter.id,
    });
    const after = buildHandover([...entries, reply]);
    expect(after.unanswered.map((entry) => entry.id)).toEqual([W.freeTextIn, W.taggedIn]);
    expect(after.undelivered.map((view) => view.entry.id)).toEqual([
      toPeter2.id,
      toHans3.id,
      reply.id,
    ]);
  });

  it("a reply by phone removes the incoming item too, and is no order itself (P3-07)", () => {
    const reply = plainOut({
      counterpartyId: PETER,
      text: "Ringede tilbage: bliv der",
      at: "2026-10-28T19:56:00Z",
      transport: "phone",
    });
    const after = buildHandover([...entries, { ...reply, refersTo: fromPeter.id }]);
    expect(after.unanswered.map((entry) => entry.id)).toEqual([W.freeTextIn, W.taggedIn]);
    expect(after.undelivered.map((view) => view.entry.id)).toEqual([toPeter2.id, toHans3.id]);
  });

  it("a retry moves a given-up message back among the undelivered; a given-up by hand with a reason keeps it given up", () => {
    const retried = statusChange({ refersTo: toPeter1.id, to: "sent", at: "2026-10-28T20:00:00Z" });
    const after = buildHandover([...entries, retried]);
    expect(after.givenUp).toEqual([]);
    expect(after.undelivered.map((view) => view.entry.id)).toEqual([
      toPeter1.id,
      toPeter2.id,
      toHans3.id,
    ]);

    const byOperator = statusChange({
      refersTo: toPeter1.id,
      to: "given_up",
      at: "2026-10-28T20:00:00Z",
      text: "Peter står her",
    });
    const afterReason = buildHandover([...entries, byOperator]);
    expect(afterReason.givenUp.map((view) => view.entry.id)).toEqual([toPeter1.id]);
    expect(afterReason.givenUp[0]?.history.at(-1)?.entry.text).toBe("Peter står her");
  });

  it("a message handed over to a courier leaves the given-up list and the undelivered card; a retry brings it back (P5-03)", () => {
    expect(handoffReason("mesh")).toBeNull();
    for (const transport of ["courier", "phone", "verbal"] as const) {
      const handed = statusChange({
        refersTo: toPeter1.id,
        to: "given_up",
        at: "2026-10-28T20:00:00Z",
        text: handoffReason(transport) ?? "",
      });
      const after = [...entries, handed];
      expect(buildHandover(after).givenUp).toEqual([]);
      expect(buildHandover(after).undelivered.map((view) => view.entry.id)).toEqual([
        toPeter2.id,
        toHans3.id,
      ]);
      const listed = (list: JournalEntry[]) =>
        (undeliveredItems(list).get(PETER) ?? []).map((item) => item.message.id);
      expect(listed(entries)).toContain(toPeter1.id);
      expect(listed(after)).not.toContain(toPeter1.id);
      // The journal's row is still a given-up message.
      const view = messageViews(buildTimeline(after)).find((v) => v.entry.id === toPeter1.id);
      expect(view?.status).toBe("given_up");
      const retried = statusChange({
        refersTo: toPeter1.id,
        to: "sent",
        at: "2026-10-28T20:05:00Z",
      });
      const failed = statusChange({
        refersTo: toPeter1.id,
        to: "given_up",
        at: "2026-10-28T20:06:00Z",
        text: "no ack after 3 attempts",
      });
      expect(listed([...after, retried])).toContain(toPeter1.id);
      expect(buildHandover([...after, retried, failed]).givenUp.map((v) => v.entry.id)).toEqual([
        toPeter1.id,
      ]);
    }
  });

  it("a batch is opened up: one item per recipient, each with its own status", () => {
    const BATCH = "01JB8ZK3QX9V2M4N6P8R0T2X10";
    const a = messageOut({
      counterpartyId: HANS,
      text: "Meld status",
      at: "2026-10-28T20:10:00Z",
      batchId: BATCH,
    });
    const b = messageOut({
      counterpartyId: PETER,
      text: "Meld status",
      at: "2026-10-28T20:10:01Z",
      batchId: BATCH,
    });
    const c = messageOut({
      counterpartyId: RADIO3,
      text: "Meld status",
      at: "2026-10-28T20:10:02Z",
      batchId: BATCH,
    });
    const chain = [
      statusChange({ refersTo: a.id, to: "sent", at: "2026-10-28T20:10:05Z" }),
      statusChange({ refersTo: a.id, to: "delivered", at: "2026-10-28T20:10:09Z" }),
      statusChange({ refersTo: b.id, to: "sent", at: "2026-10-28T20:10:15Z" }),
      statusChange({
        refersTo: b.id,
        to: "given_up",
        at: "2026-10-28T20:11:30Z",
        text: "no ack after 3 attempts",
      }),
    ];
    const views = messageViews(buildTimeline([...entries, a, b, c, ...chain]));
    // The walkthrough's order and the courier record, the three extras, the three of the batch.
    expect(views).toHaveLength(8);
    expect(views.filter((view) => view.entry.batchId === BATCH)).toHaveLength(3);
    expect(undeliveredOrders(views).map((view) => view.entry.id)).toEqual([
      toPeter2.id,
      toHans3.id,
      c.id,
    ]);
    expect(givenUpOrders(views).map((view) => view.entry.id)).toEqual([toPeter1.id, b.id]);
  });

  it("the walkthrough alone: nothing undelivered (the order is delivered, the courier record has no status), nothing given up, the reply unanswered", () => {
    const alone = buildHandover(walkthrough.entries);
    expect(alone.undelivered).toEqual([]);
    expect(alone.givenUp).toEqual([]);
    expect(alone.unanswered.map((entry) => entry.id)).toEqual([W.freeTextIn, W.taggedIn]);
    // The courier record's follow-up was a point, closed: the handover's first list is empty.
    expect(alone.points).toEqual([]);
  });

  it("an empty incident has empty lists", () => {
    expect(buildHandover([])).toEqual({
      points: [],
      undelivered: [],
      givenUp: [],
      unanswered: [],
    });
  });

  it("the open points are the first list, oldest first; a closed point leaves it and a reopened one is back (P3-05)", () => {
    const point = (refersTo: string, text: string, at: string): JournalEntry => ({
      ...stamp(at),
      type: "point",
      refersTo,
      text,
    });
    const later = point(fromPeter.id, "Hent Peter ved nr 4", "2026-10-28T19:35:00Z");
    const earlier = point(W.freeTextIn, "Kælder i nr 4: pumpe", "2026-10-28T19:06:30Z");
    const withPoints = [...entries, later, earlier];
    expect(buildHandover(withPoints).points.map((view) => view.title)).toEqual([
      "Kælder i nr 4: pumpe",
      "Hent Peter ved nr 4",
    ]);
    expect(buildHandover(withPoints).points[0]?.origin?.id).toBe(W.freeTextIn);
    const closed = statusChange({
      refersTo: earlier.id,
      to: "closed",
      at: "2026-10-28T19:45:00Z",
      text: "Pumpen er fremme",
    });
    expect(buildHandover([...withPoints, closed]).points.map((view) => view.title)).toEqual([
      "Hent Peter ved nr 4",
    ]);
    const reopened = statusChange({
      refersTo: earlier.id,
      to: "reopened",
      at: "2026-10-28T19:50:00Z",
    });
    expect(
      buildHandover([...withPoints, closed, reopened]).points.map((view) => view.title),
    ).toEqual(["Kælder i nr 4: pumpe", "Hent Peter ved nr 4"]);
    // The other lists do not move: a point is not a message and answers nothing.
    const lists = buildHandover([...withPoints, closed, reopened]);
    expect(lists.undelivered.map((view) => view.entry.id)).toEqual([toPeter2.id, toHans3.id]);
    expect(lists.unanswered.map((entry) => entry.id)).toEqual([
      W.freeTextIn,
      W.taggedIn,
      fromPeter.id,
    ]);
  });
});

describe("quiet radios", () => {
  const heard = lastHeardFrom(entries);
  const NOW = Date.parse("2026-10-28T20:00:00Z");

  it("lists the radios not heard from within the blind time, never heard first, then the quietest", () => {
    // Hans was heard 19:12 (his tagged message), Peter 19:30, radio #3 never; at 20:00 with
    // 15 min all three.
    const quiet = quietRadios(register, heard, { nowMs: NOW, blindAfterMs: 15 * MINUTE_MS });
    expect(quiet.map((row) => row.entry.label)).toEqual(["radio #3", "Hans", "Peter"]);
    expect(quiet[0]?.at).toBeNull();
    expect(quiet[1]?.at).toBe("2026-10-28T19:12:00Z");
  });

  it("a radio heard within the blind time is not quiet", () => {
    const quiet = quietRadios(register, heard, { nowMs: NOW, blindAfterMs: 40 * MINUTE_MS });
    expect(quiet.map((row) => row.entry.label)).toEqual(["radio #3", "Hans"]);
    const earlier = quietRadios(register, heard, {
      nowMs: Date.parse("2026-10-28T19:35:00Z"),
      blindAfterMs: 15 * MINUTE_MS,
    });
    expect(earlier.map((row) => row.entry.label)).toEqual(["radio #3", "Hans"]);
  });

  it("silence of exactly the blind time is not yet quiet; one more millisecond is", () => {
    const at = Date.parse("2026-10-28T19:30:00Z");
    const exact = quietRadios(register, heard, {
      nowMs: at + 15 * MINUTE_MS,
      blindAfterMs: 15 * MINUTE_MS,
    });
    expect(exact.map((row) => row.entry.label)).toEqual(["radio #3", "Hans"]);
    const over = quietRadios(register, heard, {
      nowMs: at + 15 * MINUTE_MS + 1,
      blindAfterMs: 15 * MINUTE_MS,
    });
    expect(over.map((row) => row.entry.label)).toEqual(["radio #3", "Hans", "Peter"]);
  });

  it("a message from a quiet radio removes it live", () => {
    const late = messageIn({
      counterpartyId: RADIO3,
      text: "alt vel",
      at: "2026-10-28T19:58:00Z",
      transport: "verbal",
    });
    const quiet = quietRadios(register, lastHeardFrom([...entries, late]), {
      nowMs: NOW,
      blindAfterMs: 15 * MINUTE_MS,
    });
    expect(quiet.map((row) => row.entry.label)).toEqual(["Hans", "Peter"]);
  });

  it("an empty register is no quiet radios", () => {
    expect(quietRadios([], heard, { nowMs: NOW, blindAfterMs: 15 * MINUTE_MS })).toEqual([]);
  });

  it("a contact without a radio is never quiet, heard from or not (P3-06)", () => {
    const grethe: RegisterEntry = {
      id: "01JB8ZK3QX9V2M4N6P8R0T2W72",
      label: "Grethe",
      phone: "12 34 56 78",
      createdAt: "2026-10-28T18:00:00Z",
      createdOnDevice: DEVICE,
      updatedAt: "2026-10-28T18:00:00Z",
    };
    const quiet = quietRadios([...register, grethe], heard, {
      nowMs: NOW,
      blindAfterMs: 15 * MINUTE_MS,
    });
    expect(quiet.map((row) => row.entry.label)).toEqual(["radio #3", "Hans", "Peter"]);
    // Her phone call counts as "last heard from" (P0-07), but not here.
    const call = messageIn({
      counterpartyId: grethe.id,
      text: "Der er vand i kælderen",
      at: "2026-10-28T19:00:00Z",
      transport: "phone",
    });
    const withCall = quietRadios([...register, grethe], lastHeardFrom([...entries, call]), {
      nowMs: NOW,
      blindAfterMs: 15 * MINUTE_MS,
    });
    expect(withCall.map((row) => row.entry.label)).toEqual(["radio #3", "Hans", "Peter"]);
  });
});
