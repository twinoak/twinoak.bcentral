// The handover screen's writes (P1-08) on a store with the walkthrough loaded: the one
// handover note, the status request, and "send by courier" on a given-up message — recorded
// from the New record tab since P3-01, so the copy's transport and text are the form's; since
// P3-07 the copy is a plain record with a point on it; since P4-00 the original stays given
// up with the reason on it (there is no confirmation to claim).

import { describe, expect, it } from "vitest";
import { POINT_TITLE_LENGTH, suggestedTitle } from "../lib/pointTitle.ts";
import { openTestStore } from "../test-support/testStore.ts";
import { loadWalkthrough } from "../test-support/walkthrough.ts";
import {
  HandoverError,
  STATUS_REQUEST_BODY,
  composeStatusRequest,
  handoverNoteText,
  recordHandover,
  resendByHand,
} from "./handover.ts";
import { bodyOf, pointOf, pointsFor } from "./journalView.ts";
import type { JournalStore } from "./journalStore.ts";
import { composeMessage, appendStatusChange, RecipientError } from "./outgoing.ts";
import type { JournalEntry } from "./types.ts";

const INCIDENT = "01JB8ZK3QX9V2M4N6P8R0T2W4Z";
const HANS = "01JB8ZK3QX9V2M4N6P8R0T2W50";

async function storeWithWalkthrough(): Promise<JournalStore> {
  const store = await openTestStore();
  await store.importEnvelope(loadWalkthrough());
  return store;
}

async function addPeter(store: JournalStore): Promise<string> {
  const peter = await store.createRegisterEntry({
    publicKey: "a".repeat(64),
    label: "Peter",
    origin: "issued",
  });
  return peter.id;
}

// A mesh message to Hans that was sent and given up, as the outbox leaves it.
async function givenUpToHans(store: JournalStore, body = "Kør til nr 4"): Promise<JournalEntry> {
  const { message } = await composeMessage(store, {
    incidentId: INCIDENT,
    operator: "Thomas",
    counterpartyId: HANS,
    transport: "mesh",
    body,
  });
  await appendStatusChange(store, message, "sent");
  await appendStatusChange(store, message, "given_up", "no ack after 3 attempts");
  return message;
}

describe("the handover note", () => {
  it("is exactly 'handover: ‹old› → ‹new›'", () => {
    expect(handoverNoteText("Thomas", "Anne")).toBe("handover: Thomas → Anne");
  });

  it("appends exactly one note, stamped with the operator taking over", async () => {
    const store = await storeWithWalkthrough();
    const before = await store.allEntries();
    const note = await recordHandover(store, { incidentId: INCIDENT, from: "Thomas", to: "Anne" });
    expect(note).not.toBeNull();
    expect(note).toMatchObject({
      type: "note",
      incidentId: INCIDENT,
      operator: "Anne",
      text: "handover: Thomas → Anne",
    });
    expect(note?.refersTo).toBeUndefined();
    const after = await store.allEntries();
    expect(after).toHaveLength(before.length + 1);
    expect(after.filter((entry) => !before.some((old) => old.id === entry.id))).toEqual([note]);
  });

  it("trims the names and writes nothing when the name did not change", async () => {
    const store = await storeWithWalkthrough();
    const before = await store.lastDeviceSeq();
    expect(
      await recordHandover(store, { incidentId: INCIDENT, from: "Thomas", to: " Thomas " }),
    ).toBeNull();
    expect(await store.lastDeviceSeq()).toBe(before);
    const note = await recordHandover(store, {
      incidentId: INCIDENT,
      from: " Thomas",
      to: "Anne ",
    });
    expect(note?.text).toBe("handover: Thomas → Anne");
    expect(note?.operator).toBe("Anne");
  });

  it("refuses an empty new name and writes nothing", async () => {
    const store = await storeWithWalkthrough();
    const before = await store.lastDeviceSeq();
    await expect(
      recordHandover(store, { incidentId: INCIDENT, from: "Thomas", to: "  " }),
    ).rejects.toThrow(HandoverError);
    expect(await store.lastDeviceSeq()).toBe(before);
  });
});

describe("the status request", () => {
  it("composes 'Meld status', the same text to every radio, as a pending mesh message", async () => {
    const store = await storeWithWalkthrough();
    expect(STATUS_REQUEST_BODY).toBe("Meld status");
    const { message } = await composeStatusRequest(store, {
      incidentId: INCIDENT,
      operator: "Anne",
      counterpartyId: HANS,
    });
    expect(message).toMatchObject({
      type: "message_out",
      transport: "mesh",
      counterpartyId: HANS,
      text: "Meld status",
      operator: "Anne",
      incidentId: INCIDENT,
    });
    expect(await store.statusOf(message.id)).toBe("pending");

    const peter = await addPeter(store);
    const second = await composeStatusRequest(store, {
      incidentId: INCIDENT,
      operator: "Anne",
      counterpartyId: peter,
    });
    expect(second.message.text).toBe("Meld status");
    // A second request to Hans is one more message with the same text.
    const third = await composeStatusRequest(store, {
      incidentId: INCIDENT,
      operator: "Anne",
      counterpartyId: HANS,
    });
    expect(third.message.text).toBe("Meld status");
    expect(third.message.id).not.toBe(message.id);
  });

  it("carries the ØVELSE prefix in a drill incident", async () => {
    const store = await storeWithWalkthrough();
    const drill = await store.createIncident({ name: "Øvelse", createdBy: "Thomas", drill: true });
    const { message } = await composeStatusRequest(store, {
      incidentId: drill.id,
      operator: "Thomas",
      counterpartyId: HANS,
    });
    expect(message.text).toBe("ØVELSE Meld status");
  });

  it("refuses a contact without a radio and an unknown id, and stores nothing (P3-06)", async () => {
    const store = await storeWithWalkthrough();
    const grethe = await store.createRegisterEntry({ label: "Grethe", phone: "12 34 56 78" });
    const before = await store.lastDeviceSeq();
    await expect(
      composeStatusRequest(store, {
        incidentId: INCIDENT,
        operator: "Anne",
        counterpartyId: grethe.id,
      }),
    ).rejects.toBeInstanceOf(RecipientError);
    await expect(
      composeStatusRequest(store, {
        incidentId: INCIDENT,
        operator: "Anne",
        counterpartyId: "01JB8ZK3QX9V2M4N6P8R0T2X00",
      }),
    ).rejects.toBeInstanceOf(RecipientError);
    expect(await store.lastDeviceSeq()).toBe(before);
  });
});

describe("send by courier", () => {
  it("writes a plain courier copy with the same body, opens a point on it titled from the text, and records the reason on the original, which stays given up (P3-07, P4-00)", async () => {
    const store = await storeWithWalkthrough();
    const original = await givenUpToHans(store);
    expect(original.text).toBe("Kør til nr 4");
    expect(bodyOf(original)).toBe("Kør til nr 4");
    const before = await store.lastDeviceSeq();

    const { copy, point, givenUp } = await resendByHand(store, original, {
      operator: "Anne",
      transport: "courier",
      body: bodyOf(original),
      reason: "sent via Courier",
    });
    expect(copy).toMatchObject({
      type: "message_out",
      transport: "courier",
      counterpartyId: HANS,
      text: "Kør til nr 4",
      operator: "Anne",
      incidentId: INCIDENT,
    });
    expect(copy.refersTo).toBeUndefined();
    expect(copy.batchId).toBeUndefined();
    // The copy has no chain; the follow-up is the point, open, on the copy.
    expect(await store.statusOf(copy.id)).toBeNull();
    expect(point).toMatchObject({
      type: "point",
      refersTo: copy.id,
      text: "Kør til nr 4",
      operator: "Anne",
      incidentId: INCIDENT,
    });
    const views = pointsFor(await store.entriesForIncident(INCIDENT));
    expect(pointOf(views, copy.id)).toMatchObject({ state: "open", title: "Kør til nr 4" });
    expect(await store.entriesReferringTo(copy.id)).toEqual([point]);
    expect(givenUp).toMatchObject({
      type: "status_change",
      refersTo: original.id,
      newStatus: "given_up",
      text: "sent via Courier",
      operator: "Anne",
    });
    // Still given up — no confirmation is claimed — with the reason as the last of its history.
    expect(await store.statusOf(original.id)).toBe("given_up");
    expect((await store.entriesReferringTo(original.id)).map((e) => e.text)).toEqual([
      undefined,
      "no ack after 3 attempts",
      "sent via Courier",
    ]);
    // Three entries, nothing else; the original is untouched.
    expect(await store.lastDeviceSeq()).toBe(before + 3);
    expect(await store.getEntry(original.id)).toEqual(original);
  });

  it("the point's title is the copy's text shortened at a word boundary (lib/pointTitle.ts)", async () => {
    const store = await storeWithWalkthrough();
    const original = await givenUpToHans(store);
    const long =
      "Kør til Nørregade 4 og hent pumpen i kælderen, aflever den hos Hans og meld tilbage når du er fremme ved klubhuset";
    const { copy, point } = await resendByHand(store, original, {
      operator: "Anne",
      transport: "courier",
      body: long,
      reason: "sent via Courier",
    });
    expect(copy.text).toBe(long);
    const title = point.text ?? "";
    expect(title).toBe(suggestedTitle(long));
    expect(title.length).toBeLessThanOrEqual(POINT_TITLE_LENGTH);
    expect(title.length).toBeLessThan(long.length);
    expect(long.startsWith(title)).toBe(true);
    expect(long.charAt(title.length)).toBe(" ");
  });

  it("refuses a message that is not given up, and writes nothing", async () => {
    const store = await storeWithWalkthrough();
    const { message } = await composeMessage(store, {
      incidentId: INCIDENT,
      operator: "Thomas",
      counterpartyId: HANS,
      transport: "mesh",
      body: "x",
    });
    await appendStatusChange(store, message, "sent");
    const before = await store.lastDeviceSeq();
    const courier = {
      operator: "Anne",
      transport: "courier" as const,
      body: "x",
      reason: "r",
    };
    await expect(resendByHand(store, message, courier)).rejects.toThrow(HandoverError);
    const incoming = (await store.allEntries()).find(
      (entry) => entry.type === "message_in",
    ) as JournalEntry;
    await expect(resendByHand(store, incoming, courier)).rejects.toThrow(HandoverError);
    expect(await store.lastDeviceSeq()).toBe(before);
    // A delivered message is final and cannot be resent this way either.
    await appendStatusChange(store, message, "delivered");
    await expect(resendByHand(store, message, courier)).rejects.toThrow(HandoverError);
    expect(await store.statusOf(message.id)).toBe("delivered");
  });

  it("the copy carries the text as recorded and the transport the form chose; the radio is refused", async () => {
    const store = await storeWithWalkthrough();
    const original = await givenUpToHans(store);
    const before = await store.lastDeviceSeq();
    await expect(
      resendByHand(store, original, {
        operator: "Anne",
        transport: "mesh",
        body: "Kør til nr 4",
        reason: "r",
      }),
    ).rejects.toThrow(HandoverError);
    expect(await store.lastDeviceSeq()).toBe(before);
    expect(await store.statusOf(original.id)).toBe("given_up");

    const { copy, point, givenUp } = await resendByHand(store, original, {
      operator: "Anne",
      transport: "phone",
      body: "Kør til nr 4, Peter har nøglen",
      reason: "sent via Phone",
    });
    expect(copy).toMatchObject({
      transport: "phone",
      text: "Kør til nr 4, Peter har nøglen",
    });
    expect(point.text).toBe("Kør til nr 4, Peter har nøglen");
    expect(givenUp.text).toBe("sent via Phone");
    expect(await store.statusOf(original.id)).toBe("given_up");
  });

  it("a courier record cannot be resent this way: it has no status and is never given up (P3-07)", async () => {
    const store = await storeWithWalkthrough();
    const { message } = await composeMessage(store, {
      incidentId: INCIDENT,
      operator: "Thomas",
      counterpartyId: HANS,
      transport: "courier",
      body: "Pumpe",
    });
    expect(await store.statusOf(message.id)).toBeNull();
    const before = await store.lastDeviceSeq();
    await expect(
      resendByHand(store, message, {
        operator: "Thomas",
        transport: "courier",
        body: bodyOf(message),
        reason: "again",
      }),
    ).rejects.toThrow(HandoverError);
    expect(await store.lastDeviceSeq()).toBe(before);
    // The walkthrough's own courier record likewise.
    const walkthroughCourier = (await store.getEntry("01JB8ZK3QX9V2M4N6P8R0T2W59")) as JournalEntry;
    await expect(
      resendByHand(store, walkthroughCourier, {
        operator: "Thomas",
        transport: "courier",
        body: "x",
        reason: "again",
      }),
    ).rejects.toThrow(HandoverError);
  });

  it("in a drill the copy carries no prefix: the ØVELSE prefix is the radio's, read off the original's body", async () => {
    const store = await storeWithWalkthrough();
    const drill = await store.createIncident({ name: "Øvelse", createdBy: "Thomas", drill: true });
    const { message } = await composeMessage(store, {
      incidentId: drill.id,
      operator: "Thomas",
      counterpartyId: HANS,
      transport: "mesh",
      body: "Meld status",
    });
    expect(message.text).toBe("ØVELSE Meld status");
    await appendStatusChange(store, message, "given_up", "no radio");
    const { copy, point } = await resendByHand(store, message, {
      operator: "Thomas",
      transport: "courier",
      body: bodyOf(message),
      reason: "r",
    });
    expect(copy.text).toBe("Meld status");
    expect(copy.incidentId).toBe(drill.id);
    expect(point.text).toBe("Meld status");
  });
});
