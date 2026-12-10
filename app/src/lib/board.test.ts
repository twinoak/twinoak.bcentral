// The board's rules (P4-13) over the contract walkthrough plus a few entries: the size from
// the URL, which incident the board shows, the open points with the recently closed ones
// struck through, the undelivered messages with a running send-to-all as one row, the last
// twelve lines, the operator on duty off the latest handover note, the staleness band's rule
// and the box's time off a Date header.

import { describe, expect, it } from "vitest";
import { buildTimeline, pointsFor } from "../store/journalView.ts";
import { handoffReason } from "../store/handoff.ts";
import { handoverNoteText } from "../store/handover.ts";
import type { Incident, JournalEntry } from "../store/types.ts";
import { loadWalkthrough } from "../test-support/walkthrough.ts";
import {
  BOARD_STALE_AFTER_MS,
  LATEST_ROWS,
  RECENTLY_CLOSED_MS,
  boardFreshness,
  boardPoints,
  boardSizeFrom,
  boardUndelivered,
  latestRows,
  offsetFromDateHeader,
  operatorOnDuty,
  pickBoardIncident,
} from "./board.ts";

const walkthrough = loadWalkthrough();
const INCIDENT = "01JB8ZK3QX9V2M4N6P8R0T2W4Z";
const DEVICE = "01JB8ZK3QX9V2M4N6P8R0T2W4Y";
const HANS = "01JB8ZK3QX9V2M4N6P8R0T2W50";
const PETER = "01JB8ZK3QX9V2M4N6P8R0T2W70";
// The walkthrough's first order (delivered) and its free-text reply: origins for the points
// below (the walkthrough's own point is on its courier record, closed 19:40).
const ORDER1 = "01JB8ZK3QX9V2M4N6P8R0T2W51";
const REPLY = "01JB8ZK3QX9V2M4N6P8R0T2W57";
const WALKTHROUGH_POINT_TITLE = "Peter med pumpe til nr 4 — tilbage?";

let seq = 300;
function id(n: number): string {
  return `01JB8ZK3QX9V2M4N6P8R0T5${n.toString(32).toUpperCase().padStart(3, "0")}`;
}

function stamp(timestamp: string, operator = "Thomas") {
  seq += 1;
  return {
    id: id(seq),
    incidentId: INCIDENT,
    deviceId: DEVICE,
    deviceSeq: seq,
    timestamp,
    clockTrust: "manual" as const,
    operator,
  };
}

function order(to: string, timestamp: string, text: string, batchId?: string): JournalEntry {
  return {
    ...stamp(timestamp),
    type: "message_out",
    transport: "mesh",
    counterpartyId: to,
    text,
    ...(batchId === undefined ? {} : { batchId }),
  };
}

function change(
  message: JournalEntry,
  newStatus: "sent" | "delivered" | "given_up",
  timestamp: string,
  text?: string,
): JournalEntry {
  return {
    ...stamp(timestamp),
    type: "status_change",
    refersTo: message.id,
    newStatus,
    ...(text === undefined ? {} : { text }),
  };
}

function note(timestamp: string, text: string, operator = "Thomas"): JournalEntry {
  return { ...stamp(timestamp, operator), type: "note", text };
}

describe("the board's size", () => {
  it("reads ?size from the hash's query, then from the page's query, and defaults to l", () => {
    expect(boardSizeFrom("#/board", "")).toBe("l");
    expect(boardSizeFrom("#/board?size=xl", "")).toBe("xl");
    expect(boardSizeFrom("#/board?size=l", "?size=xl")).toBe("l");
    expect(boardSizeFrom("#/board", "?seed&size=xl")).toBe("xl");
    expect(boardSizeFrom("#/board?size=huge", "")).toBe("l");
    expect(boardSizeFrom("#/board?other=1", "?size=xl")).toBe("xl");
  });
});

describe("which incident the board shows", () => {
  const older: Incident = {
    ...walkthrough.incidents[0]!,
    id: "01JB8ZK3QX9V2M4N6P8R0T5000",
    createdAt: "2026-10-20T10:00:00Z",
  };
  const newer: Incident = walkthrough.incidents[0]!;

  // The rule's cases are contract/fixtures/open-operations.json (store/
  // openOperationsFixture.test.ts holds this function to every one of them).
  it("is the open one; should more be open, the one open the longest, whatever the order given (P5-27; P5-03: the browser's selection is not read)", () => {
    const first = { incident: older, openSince: older.createdAt };
    const second = { incident: newer, openSince: newer.createdAt };
    expect(pickBoardIncident([first])).toBe(older);
    expect(pickBoardIncident([second])).toBe(newer);
    expect(pickBoardIncident([first, second])).toBe(older);
    expect(pickBoardIncident([second, first])).toBe(older);
    // Reopened after the newer one was created: the newer one has been open the longest.
    const reopened = { incident: older, openSince: "2026-10-29T08:00:00Z" };
    expect(pickBoardIncident([reopened, second])).toBe(newer);
    // Equal times: the lower id (the walkthrough's, …2W4Z before …5000), not the order given.
    const tied = { incident: newer, openSince: older.createdAt };
    expect(newer.id < older.id).toBe(true);
    expect(pickBoardIncident([tied, first])).toBe(newer);
    expect(pickBoardIncident([first, tied])).toBe(newer);
  });

  it("else none", () => {
    expect(pickBoardIncident([])).toBeNull();
  });
});

describe("the points column", () => {
  // An open point on the first order, and a point on the reply closed at 19:42 — two minutes
  // after the walkthrough's own point was closed (19:40), so the two closed ones differ in time.
  const openPoint: JournalEntry = {
    ...stamp("2026-10-28T19:20:00Z"),
    type: "point",
    refersTo: ORDER1,
    text: "Hent nøglen hos Peter",
  };
  const laterPoint: JournalEntry = {
    ...stamp("2026-10-28T19:25:00Z"),
    type: "point",
    refersTo: REPLY,
    text: "Ring til kommunen",
  };
  const laterClosed: JournalEntry = {
    ...stamp("2026-10-28T19:42:00Z"),
    type: "status_change",
    refersTo: laterPoint.id,
    newStatus: "closed",
    text: "ringet",
  };
  const points = pointsFor([...walkthrough.entries, openPoint, laterPoint, laterClosed]);

  it("lists the open points first, then the ones closed within ten minutes, newest closed first, struck through", () => {
    const rows = boardPoints(points, Date.parse("2026-10-28T19:45:00Z"));
    expect(rows.map((row) => [row.view.title, row.closed])).toEqual([
      ["Hent nøglen hos Peter", false],
      ["Ring til kommunen", true],
      [WALKTHROUGH_POINT_TITLE, true],
    ]);
    // Eleven minutes after the walkthrough's point was closed it is gone; the later one stays.
    expect(
      boardPoints(points, Date.parse("2026-10-28T19:51:00Z")).map((row) => row.view.title),
    ).toEqual(["Hent nøglen hos Peter", "Ring til kommunen"]);
  });

  it("drops a closed point the moment the ten minutes are over", () => {
    const closedAt = Date.parse(laterClosed.timestamp);
    const titles = (nowMs: number) =>
      boardPoints(points, nowMs)
        .filter((row) => row.closed)
        .map((row) => row.view.title);
    expect(titles(closedAt + RECENTLY_CLOSED_MS - 1)).toEqual(["Ring til kommunen"]);
    expect(titles(closedAt + RECENTLY_CLOSED_MS)).toEqual([]);
  });
});

describe("the undelivered column", () => {
  it("lists pending, sent and given-up radio messages oldest first, with the attempt, and leaves delivered ones out", () => {
    const pending = order(HANS, "2026-10-28T19:30:00Z", "Meld status");
    const sent = order(PETER, "2026-10-28T19:20:00Z", "Er der strøm?");
    const resent = change(sent, "sent", "2026-10-28T19:21:00Z", "attempt 2/3");
    const gaveUp = order(HANS, "2026-10-28T19:10:00Z", "Hent pumpen");
    const rows = buildTimeline([
      ...walkthrough.entries,
      pending,
      sent,
      change(sent, "sent", "2026-10-28T19:20:05Z"),
      resent,
      gaveUp,
      change(gaveUp, "sent", "2026-10-28T19:10:05Z"),
      change(gaveUp, "given_up", "2026-10-28T19:11:00Z", "no ack after 3 attempts"),
    ]);
    const items = boardUndelivered(rows);
    expect(items.map((item) => [item.text, item.state, item.attempt, item.kind])).toEqual([
      ["Hent pumpen", "givenUp", null, "message"],
      ["Er der strøm?", "waiting", "attempt 2/3", "message"],
      ["Meld status", "waiting", null, "message"],
    ]);
    expect(items.every((item) => item.progress === null)).toBe(true);
    // The walkthrough's delivered order and its courier record (no chain) are not listed.
    expect(items.some((item) => item.text.startsWith("Kør til"))).toBe(false);
  });

  it("shows a running send-to-all as one row with its progress, given up once nothing waits, gone when all are delivered", () => {
    const batchId = "01JB8ZK3QX9V2M4N6P8R0T5B01";
    const a = order(HANS, "2026-10-28T19:40:00Z", "ØVELSE Meld status for jeres vej", batchId);
    const b = order(PETER, "2026-10-28T19:40:00Z", "ØVELSE Meld status for jeres vej", batchId);
    const c = order(
      "01JB8ZK3QX9V2M4N6P8R0T2W71",
      "2026-10-28T19:40:00Z",
      "ØVELSE Meld status for jeres vej",
      batchId,
    );
    const running = [
      a,
      b,
      c,
      change(a, "sent", "2026-10-28T19:40:05Z"),
      change(a, "delivered", "2026-10-28T19:40:10Z"),
      change(b, "sent", "2026-10-28T19:40:15Z"),
    ];
    const [row] = boardUndelivered(buildTimeline(running));
    expect(row).toMatchObject({
      kind: "batch",
      id: batchId,
      counterpartyId: null,
      text: "Meld status for jeres vej",
      drill: true,
      state: "waiting",
      progress: { delivered: 1, total: 3, givenUp: 0 },
    });
    const given = [
      ...running,
      change(b, "delivered", "2026-10-28T19:40:20Z"),
      change(c, "sent", "2026-10-28T19:40:25Z"),
      change(c, "given_up", "2026-10-28T19:41:00Z"),
    ];
    expect(boardUndelivered(buildTimeline(given))[0]).toMatchObject({
      state: "givenUp",
      progress: { delivered: 2, total: 3, givenUp: 1 },
    });
    // The one that gave up is sent by courier (P5-03): nothing is left to decide.
    const reason = handoffReason("courier") ?? "";
    const handed = change(c, "given_up", "2026-10-28T19:41:30Z", reason);
    expect(boardUndelivered(buildTimeline([...given, handed]))).toEqual([]);
    // With another recipient still out, the row stays and counts no give-up.
    const stillOut = [...running, change(c, "given_up", "2026-10-28T19:41:30Z", reason)];
    expect(boardUndelivered(buildTimeline(stillOut))[0]).toMatchObject({
      state: "waiting",
      progress: { delivered: 1, total: 3, givenUp: 0 },
    });
    const done = [
      ...given,
      change(c, "sent", "2026-10-28T19:42:00Z"),
      change(c, "delivered", "2026-10-28T19:42:05Z"),
    ];
    expect(boardUndelivered(buildTimeline(done))).toEqual([]);
  });
});

describe("the latest column", () => {
  it("is the newest twelve rows of the timeline", () => {
    // After the walkthrough's last entry (the incident closed at 21:00).
    const extra: JournalEntry[] = [];
    for (let i = 0; i < 15; i++) {
      extra.push(note(`2026-10-28T22:${String(i).padStart(2, "0")}:00Z`, `note ${i}`));
    }
    const rows = buildTimeline([...walkthrough.entries, ...extra]);
    const latest = latestRows(rows);
    expect(latest).toHaveLength(LATEST_ROWS);
    expect(latest[0]?.entry.text).toBe("note 14");
    expect(latest[11]?.entry.text).toBe("note 3");
    expect(latestRows(rows.slice(0, 3))).toHaveLength(3);
  });
});

describe("the operator on duty", () => {
  const incident = walkthrough.incidents[0]!;

  it("is the operator of the latest handover note", () => {
    const entries = [
      ...walkthrough.entries,
      note("2026-10-28T20:00:00Z", handoverNoteText("Thomas", "Mette"), "Mette"),
      note("2026-10-28T21:00:00Z", handoverNoteText("Mette", "Anne"), "Anne"),
      note("2026-10-28T21:30:00Z", "handover planned, not done"),
    ];
    expect(operatorOnDuty(entries, incident)).toBe("Anne");
  });

  it("falls back to who opened the incident, and to nothing without one", () => {
    expect(operatorOnDuty(walkthrough.entries, incident)).toBe(incident.createdBy);
    expect(operatorOnDuty([], null)).toBeNull();
  });
});

describe("the staleness band", () => {
  const now = 1_000_000;

  it("is live while the stream spoke within 30 s, silent after", () => {
    expect(boardFreshness("live", now - 14_000, now)).toBe("live");
    expect(boardFreshness("live", now - BOARD_STALE_AFTER_MS, now)).toBe("live");
    expect(boardFreshness("live", now - BOARD_STALE_AFTER_MS - 1, now)).toBe("silent");
  });

  it("is lost when the client lost the stream and silent 30 s later, offline when no hub answers, logged out behind the gate", () => {
    expect(boardFreshness("stale", now - 5_000, now)).toBe("lost");
    expect(boardFreshness("stale", now - BOARD_STALE_AFTER_MS - 1, now)).toBe("silent");
    expect(boardFreshness("unreachable", now - 5_000, now)).toBe("offline");
    expect(boardFreshness("loggedOut", null, now)).toBe("loggedOut");
    expect(boardFreshness("setup", null, now)).toBe("loggedOut");
  });

  it("is connecting before the first word, and keeps reading the clock during a round", () => {
    expect(boardFreshness("idle", null, now)).toBe("connecting");
    expect(boardFreshness("syncing", null, now)).toBe("connecting");
    expect(boardFreshness("syncing", now - 1_000, now)).toBe("live");
    expect(boardFreshness("syncing", now - 60_000, now)).toBe("silent");
  });
});

describe("the box's time", () => {
  it("reads the offset off the Date header at the request's midpoint, the second at its middle", () => {
    const header = "Tue, 28 Oct 2026 19:45:00 GMT";
    const sent = Date.parse("2026-10-28T19:40:00.000Z");
    // The PC is five minutes behind the box; the request took 200 ms.
    expect(offsetFromDateHeader(header, sent, sent + 200)).toBe(5 * 60_000 + 500 - 100);
    // A PC ahead of the box: a negative offset.
    const ahead = Date.parse("2026-10-28T19:46:00.000Z");
    expect(offsetFromDateHeader(header, ahead, ahead)).toBe(-60_000 + 500);
  });

  it("is null without a header or with one that is not a date", () => {
    expect(offsetFromDateHeader(null, 0, 0)).toBeNull();
    expect(offsetFromDateHeader("yesterday", 0, 0)).toBeNull();
  });
});
