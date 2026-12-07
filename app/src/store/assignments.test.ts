// Assignments (P4-14) over the store and as pure rules: assign writes `assignment` true,
// release writes false, the current assignments are the latest entry per pair, an incoming
// message by hand is tagged with its sender's current points (and untagged after a release), an
// outgoing message and a note carry the point the operator chose, and the point view filters
// the journal to what is tagged with the point plus its origin and history.

import { describe, expect, it } from "vitest";
import { openTestStore } from "../test-support/testStore.ts";
import { loadWalkthrough } from "../test-support/walkthrough.ts";
import {
  AssignmentError,
  assignContact,
  assignedContacts,
  assignmentsByContact,
  assignmentsByPoint,
  chosenTags,
  currentAssignments,
  incomingTags,
  releaseContact,
} from "./assignments.ts";
import type { JournalStore } from "./journalStore.ts";
import { entriesForPoint } from "./journalView.ts";
import { appendNote } from "./manual.ts";
import { closePoint, openPoint, reopenPoint } from "./points.ts";
import { recordByHand } from "./record.ts";
import { validateJournalEntry } from "./schema.ts";
import type { JournalEntry } from "./types.ts";

const INCIDENT = "01JB8ZK3QX9V2M4N6P8R0T2W4Z";
const HANS = "01JB8ZK3QX9V2M4N6P8R0T2W50";
const W = {
  courier2Point: "01JB8ZK3QX9V2M4N6P8R0T2W60",
  hansAssigned: "01JB8ZK3QX9V2M4N6P8R0T2W64",
  taggedIn: "01JB8ZK3QX9V2M4N6P8R0T2W65",
};

function stored(entry: JournalEntry): JournalEntry {
  expect(validateJournalEntry(entry), JSON.stringify(validateJournalEntry.errors)).toBe(true);
  return entry;
}

async function storeWithWalkthrough(): Promise<JournalStore> {
  const store = await openTestStore();
  await store.importEnvelope(loadWalkthrough());
  return store;
}

// A store with Grethe (no radio), an open point on a note, and nothing assigned yet.
async function rig(): Promise<{ store: JournalStore; grethe: string; point: JournalEntry }> {
  const store = await storeWithWalkthrough();
  const grethe = (await store.createRegisterEntry({ label: "Grethe", phone: "12 34 56 78" })).id;
  const note = await appendNote(store, {
    incidentId: INCIDENT,
    operator: "Anne",
    text: "Træ over Søndergade",
  });
  const point = await openPoint(store, note, { operator: "Anne", title: "Træ over Søndergade" });
  return { store, grethe, point };
}

describe("the walkthrough's assignment", () => {
  it("Hans is assigned to the point from 19:10:30 and his message at 19:12 is tagged with it", () => {
    const { entries } = loadWalkthrough();
    const assignment = entries.find((entry) => entry.id === W.hansAssigned);
    expect(assignment).toMatchObject({
      type: "assignment",
      refersTo: W.courier2Point,
      counterpartyId: HANS,
      assigned: true,
    });
    expect(currentAssignments(entries, HANS)).toEqual([W.courier2Point]);
    expect(assignedContacts(entries, W.courier2Point)).toEqual([HANS]);
    // Before the assignment: nothing.
    expect(currentAssignments(entries, HANS, Date.parse("2026-10-28T19:10:00Z"))).toEqual([]);
    expect(currentAssignments(entries, HANS, Date.parse("2026-10-28T19:10:30Z"))).toEqual([
      W.courier2Point,
    ]);
    const tagged = entries.find((entry) => entry.id === W.taggedIn);
    expect(tagged).toMatchObject({
      type: "message_in",
      counterpartyId: HANS,
      pointIds: [W.courier2Point],
    });
    expect(assignmentsByPoint(entries)).toEqual(new Map([[W.courier2Point, [HANS]]]));
    expect(assignmentsByContact(entries)).toEqual(new Map([[HANS, [W.courier2Point]]]));
  });
});

describe("assign and release", () => {
  it("assign writes assignment true under the point's incident; the contact is then assigned", async () => {
    const { store, point } = await rig();
    const before = await store.lastDeviceSeq();
    const written = stored(
      await assignContact(store, point, { operator: "Bo", registerEntryId: HANS }),
    );
    expect(written).toMatchObject({
      type: "assignment",
      refersTo: point.id,
      counterpartyId: HANS,
      assigned: true,
      operator: "Bo",
      incidentId: INCIDENT,
    });
    expect(written.text).toBeUndefined();
    expect(written.transport).toBeUndefined();
    expect(await store.lastDeviceSeq()).toBe(before + 1);
    const entries = await store.entriesForIncident(INCIDENT);
    // The walkthrough's own assignment of Hans to the courier point stands beside it.
    expect(currentAssignments(entries, HANS)).toEqual([W.courier2Point, point.id].sort());
    expect(assignedContacts(entries, point.id)).toEqual([HANS]);
    store.close();
  });

  it("a contact can be assigned to several points; a second assign to the same point is refused", async () => {
    const { store, point } = await rig();
    await assignContact(store, point, { operator: "Bo", registerEntryId: HANS });
    await expect(
      assignContact(store, point, { operator: "Bo", registerEntryId: HANS }),
    ).rejects.toBeInstanceOf(AssignmentError);
    const entries = await store.entriesForIncident(INCIDENT);
    expect(
      entries.filter((entry) => entry.type === "assignment" && entry.refersTo === point.id),
    ).toHaveLength(1);
    expect(currentAssignments(entries, HANS)).toHaveLength(2);
    store.close();
  });

  it("release writes assignment false; the contact is no longer assigned; a second release is refused", async () => {
    const { store, point } = await rig();
    await assignContact(store, point, { operator: "Bo", registerEntryId: HANS });
    const released = stored(
      await releaseContact(store, point, { operator: "Bo", registerEntryId: HANS }),
    );
    expect(released).toMatchObject({
      type: "assignment",
      refersTo: point.id,
      counterpartyId: HANS,
      assigned: false,
    });
    const entries = await store.entriesForIncident(INCIDENT);
    expect(currentAssignments(entries, HANS)).toEqual([W.courier2Point]);
    expect(assignedContacts(entries, point.id)).toEqual([]);
    expect(assignmentsByPoint(entries).get(point.id)).toBeUndefined();
    await expect(
      releaseContact(store, point, { operator: "Bo", registerEntryId: HANS }),
    ).rejects.toBeInstanceOf(AssignmentError);
    // Assigned again: the latest entry wins.
    await assignContact(store, point, { operator: "Bo", registerEntryId: HANS });
    expect(assignedContacts(await store.entriesForIncident(INCIDENT), point.id)).toEqual([HANS]);
    store.close();
  });

  it("refuses a closed point, a missing contact and an entry that is not a point", async () => {
    const { store, grethe, point } = await rig();
    await expect(
      assignContact(store, point, {
        operator: "Bo",
        registerEntryId: "01JB8ZK3QX9V2M4N6P8R0T2W00",
      }),
    ).rejects.toBeInstanceOf(AssignmentError);
    const note = (await store.getEntry(point.refersTo ?? "")) as JournalEntry;
    await expect(
      assignContact(store, note, { operator: "Bo", registerEntryId: grethe }),
    ).rejects.toBeInstanceOf(AssignmentError);
    await assignContact(store, point, { operator: "Bo", registerEntryId: grethe });
    await closePoint(store, point, { operator: "Bo", reason: "Træet er væk" });
    await expect(
      assignContact(store, point, { operator: "Bo", registerEntryId: HANS }),
    ).rejects.toBeInstanceOf(AssignmentError);
    store.close();
  });

  it("closing a point releases everybody on it, one entry each; reopening assigns nobody (P5-03)", async () => {
    const { store, grethe, point } = await rig();
    await assignContact(store, point, { operator: "Bo", registerEntryId: grethe });
    await assignContact(store, point, { operator: "Bo", registerEntryId: HANS });
    const closed = await closePoint(store, point, { operator: "Carl", reason: "Træet er væk" });
    expect(closed).toMatchObject({ type: "status_change", newStatus: "closed" });
    const releases = (await store.entriesReferringTo(point.id)).filter(
      (entry) => entry.type === "assignment" && entry.assigned === false,
    );
    expect(releases.map((entry) => entry.counterpartyId).sort()).toEqual([grethe, HANS].sort());
    expect(releases.every((entry) => entry.operator === "Carl")).toBe(true);
    const entries = await store.entriesForIncident(INCIDENT);
    expect(assignedContacts(entries, point.id)).toEqual([]);
    // The other point Hans is on is untouched.
    expect(currentAssignments(entries, HANS)).toEqual([W.courier2Point]);
    const before = await store.lastDeviceSeq();
    await reopenPoint(store, point, { operator: "Carl" });
    expect(await store.lastDeviceSeq()).toBe(before + 1);
    expect(assignedContacts(await store.entriesForIncident(INCIDENT), point.id)).toEqual([]);
    store.close();
  });

  it("a release is allowed on a closed point: an assignment that arrived after the close", async () => {
    const { store, grethe, point } = await rig();
    await closePoint(store, point, { operator: "Bo", reason: "Træet er væk" });
    // As another device's entry, merged after the close: assignContact refuses it here.
    await store.appendEntry({
      incidentId: INCIDENT,
      operator: "Anne",
      type: "assignment",
      refersTo: point.id,
      counterpartyId: grethe,
      assigned: true,
    });
    const released = await releaseContact(store, point, {
      operator: "Bo",
      registerEntryId: grethe,
    });
    expect(released.assigned).toBe(false);
    store.close();
  });
});

describe("the tagging rule", () => {
  it("an incoming message by phone is tagged with the caller's current points; released, the next one is untagged", async () => {
    const { store, grethe, point } = await rig();
    const untagged = stored(
      await recordByHand(store, {
        incidentId: INCIDENT,
        operator: "Anne",
        type: "message_in",
        counterpartyId: grethe,
        transport: "phone",
        text: "Ringede: træet ligger stadig",
        // What the form holds is not read for an incoming message: the rule decides.
        pointId: point.id,
      }),
    );
    expect(untagged.pointIds).toBeUndefined();

    await assignContact(store, point, { operator: "Bo", registerEntryId: grethe });
    const tagged = stored(
      await recordByHand(store, {
        incidentId: INCIDENT,
        operator: "Anne",
        type: "message_in",
        counterpartyId: grethe,
        transport: "phone",
        text: "Ringede: kommunen er på vej",
      }),
    );
    expect(tagged.pointIds).toEqual([point.id]);

    await releaseContact(store, point, { operator: "Bo", registerEntryId: grethe });
    const after = stored(
      await recordByHand(store, {
        incidentId: INCIDENT,
        operator: "Anne",
        type: "message_in",
        counterpartyId: grethe,
        transport: "phone",
        text: "Ringede: alt vel",
      }),
    );
    expect(after.pointIds).toBeUndefined();
    store.close();
  });

  it("incomingTags is the pure rule: the assignments at the moment, absent when none", () => {
    const { entries } = loadWalkthrough();
    expect(incomingTags(entries, HANS)).toEqual([W.courier2Point]);
    expect(incomingTags(entries, HANS, Date.parse("2026-10-28T19:00:00Z"))).toBeUndefined();
    expect(incomingTags(entries, "01JB8ZK3QX9V2M4N6P8R0T2W00")).toBeUndefined();
    expect(chosenTags(null)).toBeUndefined();
    expect(chosenTags("")).toBeUndefined();
    expect(chosenTags(undefined)).toBeUndefined();
    expect(chosenTags(W.courier2Point)).toEqual([W.courier2Point]);
  });

  it("an outgoing record and a note carry the point the operator chose, or nothing", async () => {
    const { store, grethe, point } = await rig();
    const record = stored(
      await recordByHand(store, {
        incidentId: INCIDENT,
        operator: "Anne",
        type: "message_out",
        counterpartyId: grethe,
        transport: "phone",
        text: "Ringede: vi sender Peter",
        pointId: point.id,
      }),
    );
    expect(record.pointIds).toEqual([point.id]);
    const note = stored(
      await recordByHand(store, {
        incidentId: INCIDENT,
        operator: "Anne",
        type: "note",
        text: "Saven hentet",
        pointId: point.id,
      }),
    );
    expect(note.pointIds).toEqual([point.id]);
    const plain = stored(
      await recordByHand(store, {
        incidentId: INCIDENT,
        operator: "Anne",
        type: "note",
        text: "Pause",
      }),
    );
    expect(plain.pointIds).toBeUndefined();
    expect(plain).not.toHaveProperty("pointIds");
    store.close();
  });
});

describe("the point view as a filter", () => {
  it("keeps what is tagged with the point, the point, its origin and what refers to them; All is everything", () => {
    const { entries } = loadWalkthrough();
    const shown = entriesForPoint(entries, W.courier2Point);
    const ids = shown.map((entry) => entry.id);
    expect(ids).toEqual([
      "01JB8ZK3QX9V2M4N6P8R0T2W59", // the courier record: the origin
      W.courier2Point,
      "01JB8ZK3QX9V2M4N6P8R0T2W61", // the point's closing
      W.hansAssigned,
      W.taggedIn,
    ]);
    // The order of the list is kept, and nothing of another point or of none.
    expect(shown.map((entry) => entries.indexOf(entry))).toEqual(
      [...ids.keys()].map((i) => entries.indexOf(shown[i] as JournalEntry)),
    );
    expect(entriesForPoint(entries, "01JB8ZK3QX9V2M4N6P8R0T2W00")).toEqual([]);
  });

  it("a tagged radio message brings its status chain and its corrections along, not its reply", () => {
    const { entries } = loadWalkthrough();
    const base = entries[0] as JournalEntry;
    const stamp = (n: number, timestamp: string) => ({
      ...base,
      id: `01JB8ZK3QX9V2M4N6P8R0T4${n.toString(32).toUpperCase().padStart(3, "0")}`,
      deviceSeq: 100 + n,
      timestamp,
    });
    const order: JournalEntry = {
      ...stamp(1, "2026-10-28T19:50:00Z"),
      type: "message_out",
      transport: "mesh",
      counterpartyId: HANS,
      text: "Bliv ved træet",
      pointIds: [W.courier2Point],
    };
    const sent: JournalEntry = {
      ...stamp(2, "2026-10-28T19:50:02Z"),
      type: "status_change",
      refersTo: order.id,
      newStatus: "sent",
    };
    const correction: JournalEntry = {
      ...stamp(3, "2026-10-28T19:51:00Z"),
      type: "correction",
      refersTo: order.id,
      text: "Bliv ved træet på Søndergade",
    };
    const answer: JournalEntry = {
      ...stamp(4, "2026-10-28T19:52:00Z"),
      type: "message_in",
      transport: "mesh",
      counterpartyId: HANS,
      text: "Ok",
      dedupeKey: "1".repeat(64),
    };
    const reply: JournalEntry = {
      ...stamp(5, "2026-10-28T19:53:00Z"),
      type: "message_out",
      transport: "mesh",
      counterpartyId: HANS,
      refersTo: answer.id,
      text: "Tak",
    };
    const shown = entriesForPoint(
      [...entries, order, sent, correction, answer, reply],
      W.courier2Point,
    );
    expect(shown.map((entry) => entry.id)).toContain(order.id);
    expect(shown.map((entry) => entry.id)).toContain(sent.id);
    expect(shown.map((entry) => entry.id)).toContain(correction.id);
    expect(shown.map((entry) => entry.id)).not.toContain(answer.id);
    expect(shown.map((entry) => entry.id)).not.toContain(reply.id);
  });
});
