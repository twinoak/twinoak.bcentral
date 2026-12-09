import { describe, expect, it } from "vitest";
import {
  openTestStore,
  steppingClock,
  TEST_CLOCK_START,
  TEST_DEVICE_ID,
  uniqueDatabaseName,
} from "../test-support/testStore.ts";
import { loadWalkthrough } from "../test-support/walkthrough.ts";
import { createDeviceKey } from "../lib/deviceKey.ts";
import { verifyEntrySignature } from "../lib/entrySignature.ts";
import { dedupeKey } from "./dedupeKey.ts";
import { envelopeFilename } from "./export.ts";
import { DrillChangeError } from "./journalStore.ts";
import { validateEnvelope, ValidationError } from "./schema.ts";
import type { JournalEntry, NewJournalEntry } from "./types.ts";

const ULID = /^[0-9A-HJKMNP-TV-Z]{26}$/;
const INCIDENT = "01JB8ZK3QX9V2M4N6P8R0T2W4Z";
const HANS = "01JB8ZK3QX9V2M4N6P8R0T2W50";
const HANS_PUBLIC_KEY_HEX = "7a".repeat(32);

function note(text: string): NewJournalEntry {
  return { incidentId: INCIDENT, operator: "Thomas", type: "note", text };
}

function messageOut(counterpartyId: string, text: string): NewJournalEntry {
  return {
    incidentId: INCIDENT,
    operator: "Thomas",
    type: "message_out",
    transport: "mesh",
    counterpartyId,
    text,
  };
}

function messageIn(text: string, key: string): NewJournalEntry {
  return {
    incidentId: INCIDENT,
    operator: "Thomas",
    type: "message_in",
    transport: "mesh",
    counterpartyId: HANS,
    text,
    dedupeKey: key,
  };
}

function statusChange(refersTo: string, newStatus: JournalEntry["newStatus"]): NewJournalEntry {
  return { incidentId: INCIDENT, operator: "Thomas", type: "status_change", refersTo, newStatus };
}

describe("round trip of contract/examples/walkthrough.json", () => {
  it("import, export, validate: identical incidents, register and entries", async () => {
    const walkthrough = loadWalkthrough();
    const store = await openTestStore({
      deviceId: walkthrough.deviceId,
      clock: steppingClock(Date.parse(walkthrough.exportedAt)),
    });
    await store.importEnvelope(walkthrough);

    const exported = await store.exportEnvelope();
    expect(validateEnvelope(exported)).toBe(true);
    expect(exported.format).toBe("bcentral-journal");
    expect(exported.version).toBe(1);
    expect(exported.deviceId).toBe(walkthrough.deviceId);
    expect(exported.incidents).toStrictEqual(walkthrough.incidents);
    expect(exported.register).toStrictEqual(walkthrough.register);
    expect(exported.entries).toStrictEqual(walkthrough.entries);

    // The file on disk is the same thing again.
    const reparsed = JSON.parse(JSON.stringify(exported)) as typeof exported;
    expect(validateEnvelope(reparsed)).toBe(true);
    expect(reparsed.entries).toStrictEqual(walkthrough.entries);
    store.close();
  });

  it("the walkthrough's own device counter is picked up for this device", async () => {
    const walkthrough = loadWalkthrough();
    const store = await openTestStore({ deviceId: walkthrough.deviceId });
    await store.importEnvelope(walkthrough);
    expect(await store.lastDeviceSeq()).toBe(13);

    const next = await store.appendEntry(note("after import"));
    expect(next.deviceSeq).toBe(14);
    store.close();
  });

  it("another device's entries do not move this device's counter", async () => {
    const walkthrough = loadWalkthrough();
    const store = await openTestStore({ deviceId: "01JB8ZK3QX9V2M4N6P8R0T2W00" });
    await store.importEnvelope(walkthrough);
    expect(await store.lastDeviceSeq()).toBe(0);
    expect((await store.allEntries()).length).toBe(13);
    store.close();
  });

  it("is all or nothing: importing the same envelope twice leaves the store as it was", async () => {
    const walkthrough = loadWalkthrough();
    const store = await openTestStore({ deviceId: walkthrough.deviceId });
    await store.importEnvelope(walkthrough);
    await expect(store.importEnvelope(walkthrough)).rejects.toThrow();
    expect((await store.allEntries()).length).toBe(13);
    expect(await store.lastDeviceSeq()).toBe(13);
    store.close();
  });

  it("rejects an envelope that does not validate, before writing anything", async () => {
    const walkthrough = loadWalkthrough();
    const broken = { ...walkthrough, entries: [{ ...walkthrough.entries[0], deviceSeq: 0 }] };
    const store = await openTestStore({ deviceId: walkthrough.deviceId });
    await expect(store.importEnvelope(broken as unknown as typeof walkthrough)).rejects.toThrow(
      ValidationError,
    );
    expect(await store.allIncidents()).toStrictEqual([]);
    expect(await store.allEntries()).toStrictEqual([]);
    store.close();
  });
});

describe("appendEntry", () => {
  it("assigns id, deviceId, deviceSeq, timestamp and clockTrust", async () => {
    const store = await openTestStore();
    const first = await store.appendEntry(note("one"));
    const second = await store.appendEntry(note("two"));

    expect(first.id).toMatch(ULID);
    expect(second.id).toMatch(ULID);
    expect(second.id > first.id).toBe(true);
    expect(first.deviceId).toBe(TEST_DEVICE_ID);
    expect(first.deviceSeq).toBe(1);
    expect(second.deviceSeq).toBe(2);
    expect(first.timestamp).toBe(new Date(TEST_CLOCK_START).toISOString());
    expect(second.timestamp).toBe(new Date(TEST_CLOCK_START + 1000).toISOString());
    expect(first.clockTrust).toBe("manual");
    expect(first).toMatchObject({
      incidentId: INCIDENT,
      operator: "Thomas",
      type: "note",
      text: "one",
    });

    expect(await store.getEntry(first.id)).toStrictEqual(first);
    expect(await store.allEntries()).toStrictEqual([first, second]);
    store.close();
  });

  it("takes the clock trust from the clock at the time of the write", async () => {
    const store = await openTestStore({ clock: steppingClock(TEST_CLOCK_START, "unknown") });
    const entry = await store.appendEntry(note("x"));
    expect(entry.clockTrust).toBe("unknown");
    store.close();
  });

  it("does not store optional fields passed as undefined", async () => {
    const store = await openTestStore();
    const entry = await store.appendEntry({
      ...note("x"),
      refersTo: undefined,
      counterpartyId: undefined,
    });
    expect("refersTo" in entry).toBe(false);
    expect("counterpartyId" in entry).toBe(false);
    const stored = await store.getEntry(entry.id);
    expect(stored).toBeDefined();
    expect(stored !== undefined && "refersTo" in stored).toBe(false);
    store.close();
  });

  it("deviceSeq is gap-free across 1,000 appends, including a restart", async () => {
    const name = uniqueDatabaseName();
    const first = await openTestStore({ name });
    for (let i = 1; i <= 500; i += 1) {
      await first.appendEntry(note(`note ${i}`));
    }
    first.close();

    // A new store instance on the same database is the app after a browser restart.
    const second = await openTestStore({ name });
    expect(await second.lastDeviceSeq()).toBe(500);
    for (let i = 501; i <= 1000; i += 1) {
      await second.appendEntry(note(`note ${i}`));
    }

    const entries = await second.allEntries();
    expect(entries.length).toBe(1000);
    const seqs = entries.map((entry) => entry.deviceSeq).sort((a, b) => a - b);
    expect(seqs).toStrictEqual(Array.from({ length: 1000 }, (_, i) => i + 1));
    expect(await second.lastDeviceSeq()).toBe(1000);
    second.close();
  }, 120_000);

  it("gives concurrent appends distinct, consecutive deviceSeq values", async () => {
    const store = await openTestStore();
    const pending: Promise<JournalEntry>[] = [];
    for (let i = 1; i <= 25; i += 1) {
      pending.push(store.appendEntry(note(`note ${i}`)));
    }
    const seqs: number[] = [];
    for (const entry of pending) {
      seqs.push((await entry).deviceSeq);
    }
    expect([...seqs].sort((a, b) => a - b)).toStrictEqual(
      Array.from({ length: 25 }, (_, i) => i + 1),
    );
    store.close();
  });

  it("stores nothing and keeps deviceSeq when validation fails", async () => {
    const store = await openTestStore();
    await store.appendEntry(note("before"));

    const invalid: NewJournalEntry[] = [
      // message_out without a counterparty, and one without a text
      {
        incidentId: INCIDENT,
        operator: "Thomas",
        type: "message_out",
        transport: "mesh",
        text: "x",
      },
      {
        incidentId: INCIDENT,
        operator: "Thomas",
        type: "message_out",
        transport: "mesh",
        counterpartyId: HANS,
      },
      // a phone message_out with a batchId (P3-07: a plain record has none)
      {
        incidentId: INCIDENT,
        operator: "Thomas",
        type: "message_out",
        transport: "phone",
        counterpartyId: HANS,
        batchId: "01JB8ZK3QX9V2M4N6P8R0T2X10",
        text: "x",
      },
      // message_in over mesh without dedupeKey
      {
        incidentId: INCIDENT,
        operator: "Thomas",
        type: "message_in",
        transport: "mesh",
        counterpartyId: HANS,
        text: "R1",
      },
      // status_change with a counterparty
      { ...statusChange(INCIDENT, "closed"), counterpartyId: HANS },
      // note with a status
      { ...note("x"), newStatus: "sent" },
      // empty operator
      { ...note("x"), operator: "" },
      // incidentId that is not a ULID
      { ...note("x"), incidentId: "incident-1" },
      // a property the schema does not know
      { ...note("x"), extra: 1 } as unknown as NewJournalEntry,
      // a status the chain does not know
      { ...statusChange(INCIDENT, "closed"), newStatus: "lost" } as unknown as NewJournalEntry,
    ];
    for (const input of invalid) {
      await expect(store.appendEntry(input)).rejects.toThrow(ValidationError);
    }

    const entries = await store.allEntries();
    expect(entries.length).toBe(1);
    expect(await store.lastDeviceSeq()).toBe(1);
    const after = await store.appendEntry(note("after"));
    expect(after.deviceSeq).toBe(2);
    store.close();
  });

  it("a second message_in with the same dedupeKey returns the first and stores nothing", async () => {
    const store = await openTestStore();
    const key = await dedupeKey(HANS_PUBLIC_KEY_HEX, 1793214220, "R1");
    const first = await store.appendEntry(messageIn("R1", key));
    const again = await store.appendEntry(messageIn("R1", key));
    expect(again).toStrictEqual(first);
    expect((await store.allEntries()).length).toBe(1);
    expect(await store.lastDeviceSeq()).toBe(1);
    expect(await store.entryByDedupeKey(key)).toStrictEqual(first);

    const other = await store.appendEntry(
      messageIn("R1", await dedupeKey(HANS_PUBLIC_KEY_HEX, 1793214221, "R1")),
    );
    expect(other.id).not.toBe(first.id);
    expect(other.deviceSeq).toBe(2);
    store.close();
  });

  it("a radio message_out is stored as given, the text as it goes on the air; two to one recipient are two entries", async () => {
    const store = await openTestStore();
    const first = await store.appendEntry(messageOut(HANS, "Meld status"));
    const second = await store.appendEntry(messageOut(HANS, "Meld status"));
    expect(first.text).toBe("Meld status");
    expect(second.text).toBe("Meld status");
    expect(first.id).not.toBe(second.id);
    expect([first.deviceSeq, second.deviceSeq]).toEqual([1, 2]);
    expect(await store.entriesForCounterparty(HANS)).toStrictEqual([first, second]);
    // Nothing of the device's but its sequence is in meta: one key.
    expect(await store.lastDeviceSeq()).toBe(2);
    store.close();
  });
});

describe("queries", () => {
  it("finds entries by incident, counterparty and refersTo, and derives status", async () => {
    const store = await openTestStore();
    const out = await store.appendEntry(messageOut(HANS, "Meld status"));
    expect(await store.statusOf(out.id)).toBe("pending");
    const sent = await store.appendEntry(statusChange(out.id, "sent"));
    expect(await store.statusOf(out.id)).toBe("sent");
    const delivered = await store.appendEntry(statusChange(out.id, "delivered"));
    expect(await store.statusOf(out.id)).toBe("delivered");
    const inbound = await store.appendEntry(
      messageIn("Alle ok", await dedupeKey(HANS_PUBLIC_KEY_HEX, 1793214220, "Alle ok")),
    );
    expect(await store.statusOf(out.id)).toBe("delivered");
    const aside = await store.appendEntry(note("phone call"));
    // A courier record: a message_out whose status is null, not pending (P3-07).
    const courier = await store.appendEntry({
      incidentId: INCIDENT,
      operator: "Thomas",
      type: "message_out",
      transport: "courier",
      counterpartyId: HANS,
      text: "Pumpe på vej",
    });
    expect(await store.statusOf(courier.id)).toBeNull();
    await expect(store.statusOf("01JB8ZK3QX9V2M4N6P8R0T2X99")).rejects.toThrow(RangeError);

    expect(await store.entriesForIncident(INCIDENT)).toStrictEqual([
      out,
      sent,
      delivered,
      inbound,
      aside,
      courier,
    ]);
    expect(await store.entriesForIncident("01JB8ZK3QX9V2M4N6P8R0T2W99")).toStrictEqual([]);
    expect(await store.entriesForCounterparty(HANS)).toStrictEqual([out, inbound, courier]);
    expect(await store.entriesReferringTo(out.id)).toStrictEqual([sent, delivered]);
    expect(await store.entriesReferringTo(aside.id)).toStrictEqual([]);
    store.close();
  });
});

describe("incidents and register", () => {
  it("createIncident stamps id, createdAt, clockTrust, createdOnDevice and updatedAt = createdAt", async () => {
    const store = await openTestStore();
    const incident = await store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    expect(incident.id).toMatch(ULID);
    expect(incident.createdAt).toBe(new Date(TEST_CLOCK_START).toISOString());
    expect(incident.updatedAt).toBe(incident.createdAt);
    expect(incident.clockTrust).toBe("manual");
    expect(incident.createdOnDevice).toBe(TEST_DEVICE_ID);
    expect("drill" in incident).toBe(false);
    expect(await store.getIncident(incident.id)).toStrictEqual(incident);
    expect(await store.allIncidents()).toStrictEqual([incident]);
    store.close();
  });

  it("putIncident validates, replaces by id and stamps updatedAt with the write's time (P4-01)", async () => {
    const store = await openTestStore();
    const incident = await store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    await store.putIncident({ ...incident, name: "Strømsvigt 28. oktober" });
    // The stepping clock: creation read 19:00:00, the edit 19:00:01; createdAt stays.
    expect(await store.getIncident(incident.id)).toStrictEqual({
      ...incident,
      name: "Strømsvigt 28. oktober",
      updatedAt: new Date(TEST_CLOCK_START + 1000).toISOString(),
    });
    await expect(store.putIncident({ ...incident, name: "" })).rejects.toThrow(ValidationError);
    await expect(store.createIncident({ name: "", createdBy: "Thomas" })).rejects.toThrow(
      ValidationError,
    );
    expect((await store.allIncidents()).length).toBe(1);
    store.close();
  });

  it("a drill is created with drill: true, a real incident without the key, and neither can become the other (P1-05)", async () => {
    const store = await openTestStore();
    const drill = await store.createIncident({
      name: "Øvelse 2. november",
      createdBy: "Thomas",
      drill: true,
    });
    expect(drill.drill).toBe(true);
    const real = await store.createIncident({
      name: "Strømsvigt",
      createdBy: "Thomas",
      drill: false,
    });
    expect("drill" in real).toBe(false);
    expect(await store.getIncident(drill.id)).toStrictEqual(drill);
    expect(await store.getIncident(real.id)).toStrictEqual(real);

    // The flag is fixed at creation: a real incident cannot be converted to a drill or back.
    await expect(store.putIncident({ ...real, drill: true })).rejects.toBeInstanceOf(
      DrillChangeError,
    );
    await expect(store.putIncident({ ...drill, drill: false })).rejects.toBeInstanceOf(
      DrillChangeError,
    );
    const { drill: _dropped, ...withoutFlag } = drill;
    void _dropped;
    await expect(store.putIncident(withoutFlag)).rejects.toBeInstanceOf(DrillChangeError);
    expect(await store.getIncident(drill.id)).toStrictEqual(drill);
    expect(await store.getIncident(real.id)).toStrictEqual(real);

    // Anything else about an incident may still be put, with the flag as it is; an explicit
    // false on a real incident is the same kind and is stored as given (the schema allows it).
    // Every put stamps a new updatedAt (the refused ones above consumed clock readings too).
    await store.putIncident({ ...drill, name: "Øvelse, efterår" });
    const renamedDrill = await store.getIncident(drill.id);
    expect(renamedDrill).toStrictEqual({
      ...drill,
      name: "Øvelse, efterår",
      updatedAt: renamedDrill?.updatedAt,
    });
    expect((renamedDrill?.updatedAt ?? "") > drill.updatedAt).toBe(true);
    await store.putIncident({ ...real, name: "Strømsvigt 28. oktober", drill: false });
    const renamedReal = await store.getIncident(real.id);
    expect(renamedReal).toStrictEqual({
      ...real,
      name: "Strømsvigt 28. oktober",
      drill: false,
      updatedAt: renamedReal?.updatedAt,
    });
    expect((renamedReal?.updatedAt ?? "") > real.updatedAt).toBe(true);
    store.close();
  });

  it("createRegisterEntry and putRegisterEntry validate and store", async () => {
    const store = await openTestStore();
    const entry = await store.createRegisterEntry({
      publicKey: HANS_PUBLIC_KEY_HEX,
      label: "Hans",
      origin: "adhoc",
      street: "Nørregade",
    });
    expect(entry.id).toMatch(ULID);
    expect(entry.createdAt).toBe(new Date(TEST_CLOCK_START).toISOString());
    expect(entry.updatedAt).toBe(entry.createdAt);
    expect(entry.createdOnDevice).toBe(TEST_DEVICE_ID);
    expect(await store.getRegisterEntry(entry.id)).toStrictEqual(entry);

    // An edit keeps the stamps of creation and gets this write's time as updatedAt (P4-01).
    await store.putRegisterEntry({ ...entry, person: "Hans Jensen" });
    expect(await store.getRegisterEntry(entry.id)).toStrictEqual({
      ...entry,
      person: "Hans Jensen",
      updatedAt: new Date(TEST_CLOCK_START + 1000).toISOString(),
    });

    await expect(
      store.putRegisterEntry({ ...entry, publicKey: HANS_PUBLIC_KEY_HEX.toUpperCase() }),
    ).rejects.toThrow(ValidationError);
    await expect(
      store.createRegisterEntry({ publicKey: "7a", label: "x", origin: "issued" }),
    ).rejects.toThrow(ValidationError);
    expect((await store.allRegisterEntries()).length).toBe(1);
    store.close();
  });

  it("exportEnvelope is validated and stamped with the device and the clock", async () => {
    const store = await openTestStore();
    const incident = await store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    const entry = await store.appendEntry(note("x"));
    const envelope = await store.exportEnvelope();
    expect(validateEnvelope(envelope)).toBe(true);
    expect(envelope.deviceId).toBe(TEST_DEVICE_ID);
    expect(envelope.exportedAt).toBe(new Date(TEST_CLOCK_START + 2000).toISOString());
    expect(envelope.incidents).toStrictEqual([incident]);
    expect(envelope.register).toStrictEqual([]);
    expect(envelope.entries).toStrictEqual([entry]);
    store.close();
  });

  it("exportEnvelope keeps drills and real incidents apart when scoped, and the drill file is named -drill (P1-05)", async () => {
    const store = await openTestStore();
    const hans = await store.createRegisterEntry({
      publicKey: HANS_PUBLIC_KEY_HEX,
      label: "Hans",
      origin: "adhoc",
    });
    const real = await store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    const drill = await store.createIncident({ name: "Øvelse", createdBy: "Thomas", drill: true });
    const realNote = await store.appendEntry({ ...note("rigtig"), incidentId: real.id });
    const drillOrder = await store.appendEntry({
      ...messageOut(hans.id, "ØVELSE Meld status"),
      incidentId: drill.id,
    });
    const drillNote = await store.appendEntry({ ...note("øvelse"), incidentId: drill.id });

    const drills = await store.exportEnvelope({ drill: true });
    expect(validateEnvelope(drills)).toBe(true);
    expect(drills.incidents).toStrictEqual([drill]);
    expect(drills.incidents.every((i) => i.drill === true)).toBe(true);
    expect(drills.entries).toStrictEqual([drillOrder, drillNote]);
    // The register is shared: the same radios in both files.
    expect(drills.register).toStrictEqual([hans]);
    expect(envelopeFilename(drills)).toMatch(/-drill\.json$/);

    const reals = await store.exportEnvelope({ drill: false });
    expect(validateEnvelope(reals)).toBe(true);
    expect(reals.incidents).toStrictEqual([real]);
    expect(reals.entries).toStrictEqual([realNote]);
    expect(reals.register).toStrictEqual([hans]);
    expect(envelopeFilename(reals)).not.toMatch(/-drill/);

    // Unscoped: everything; no -drill in the name.
    const all = await store.exportEnvelope();
    expect(all.incidents).toStrictEqual([real, drill]);
    expect(all.entries).toStrictEqual([realNote, drillOrder, drillNote]);
    expect(envelopeFilename(all)).not.toMatch(/-drill/);
    store.close();
  });
});

describe("signed entries (P4-16)", () => {
  it("appendEntry signs with the device key; the signature verifies against the key's JWK and fails on a changed copy", async () => {
    const store = await openTestStore({ sign: true });
    // No key yet: stored unsigned (nothing is recorded before enrolment in the app).
    const before = await store.appendEntry(note("before the key"));
    expect(before.signature).toBeUndefined();
    const key = await createDeviceKey(store, crypto.subtle);
    const entry = await store.appendEntry(note("signed"));
    expect(entry.signature).toMatch(/^[A-Za-z0-9_-]{86}$/);
    expect(entry.deviceSeq).toBe(2);
    expect(await verifyEntrySignature(key.publicKey, entry)).toBe(true);
    // Stored as signed; a copy with one byte changed does not verify.
    const stored = (await store.getEntry(entry.id))!;
    expect(stored.signature).toBe(entry.signature);
    expect(await verifyEntrySignature(key.publicKey, { ...stored, text: "signed." })).toBe(false);
    expect(await verifyEntrySignature(key.publicKey, { ...stored, deviceSeq: 3 })).toBe(false);
    // The run is gap-free and every later entry is signed too.
    const third = await store.appendEntry(note("third"));
    expect(third.deviceSeq).toBe(3);
    expect(await verifyEntrySignature(key.publicKey, third)).toBe(true);
    // Two writes started together take consecutive numbers, both signed over their own number.
    const [a, b] = [store.appendEntry(note("a")), store.appendEntry(note("b"))];
    const resolved = [await a, await b];
    expect(resolved.map((e) => e.deviceSeq).sort()).toEqual([4, 5]);
    for (const each of resolved) {
      expect(await verifyEntrySignature(key.publicKey, each)).toBe(true);
    }
    expect(await store.lastDeviceSeq()).toBe(5);
    store.close();
  });

  it("a store without a signer stores entries unsigned; a merged entry keeps the signature it came with", async () => {
    const store = await openTestStore();
    const own = await store.appendEntry(note("plain"));
    expect(own.signature).toBeUndefined();
    const walkthrough = loadWalkthrough();
    const theirs = { ...walkthrough.entries[5]!, signature: "A".repeat(86) };
    expect(await store.mergeEntry(theirs)).toBe("accepted");
    expect((await store.getEntry(theirs.id))?.signature).toBe("A".repeat(86));
    store.close();
  });

  it("a device's own register edits (P5-01, P5-16): unpushed they win over what is pulled; pushed, a version that reads differently replaces them once; a copy a hub sent never counts", async () => {
    const store = await openTestStore({ deviceId: "01JB8ZK3QX9V2M4N6P8R0T2W4Y" });
    const later = (iso: string, ms: number) => new Date(Date.parse(iso) + ms).toISOString();
    // Created here, singly and in a batch: both are edits no hub has answered.
    const hans = await store.createRegisterEntry({ label: "Hans" });
    const [peter] = await store.createRegisterEntries([{ label: "Peter" }]);
    expect((await store.unpushedRegister()).map((e) => e.label).sort()).toEqual(["Hans", "Peter"]);
    // Unpushed: nothing pulled replaces it, whatever its stamp says.
    const early = await store.mergeRegisterEntry({
      ...hans,
      label: "Hans Jensen",
      updatedAt: later(hans.updatedAt, 60_000),
    });
    expect(early).toEqual({ outcome: "known", replaced: null, writtenHere: false });
    expect((await store.getRegisterEntry(hans.id))?.label).toBe("Hans");
    // The hub answers the push: both rows take its stamp and are no longer unpushed.
    const hubStamp = later(hans.updatedAt, 5_000);
    await store.adoptStamps(
      [
        { id: hans.id, kind: "register", updatedAt: hubStamp },
        { id: peter!.id, kind: "register", updatedAt: hubStamp },
      ],
      new Map([
        [hans.id, hans.updatedAt],
        [peter!.id, peter!.updatedAt],
      ]),
    );
    expect((await store.getRegisterEntry(hans.id))?.updatedAt).toBe(hubStamp);
    expect(await store.unpushedRegister()).toEqual([]);
    // The same content under a newer stamp (the hub's echo, a peer's copy): stored, no news.
    const echo = await store.mergeRegisterEntry({
      ...hans,
      updatedAt: later(hubStamp, 1_000),
    });
    expect(echo).toMatchObject({ outcome: "accepted", writtenHere: false });
    // A version that reads differently replaces what this device wrote: news, once.
    const first = await store.mergeRegisterEntry({
      ...hans,
      label: "Hans Jensen",
      updatedAt: later(hubStamp, 60_000),
    });
    expect(first).toMatchObject({ outcome: "accepted", writtenHere: true });
    expect(first.replaced?.label).toBe("Hans");
    const batch = await store.mergeRegisterEntry({
      ...peter!,
      label: "Peter P.",
      updatedAt: later(hubStamp, 60_000),
    });
    expect(batch.writtenHere).toBe(true);
    // Between pulled versions the hub's stamps decide: the newer replaces, the older does not.
    const second = await store.mergeRegisterEntry({
      ...hans,
      label: "Hans J.",
      updatedAt: later(hubStamp, 120_000),
    });
    expect(second).toMatchObject({ outcome: "accepted", writtenHere: false });
    expect(second.replaced?.label).toBe("Hans Jensen");
    const stale = await store.mergeRegisterEntry({
      ...hans,
      label: "gammel",
      updatedAt: later(hubStamp, 90_000),
    });
    expect(stale).toEqual({ outcome: "known", replaced: null, writtenHere: false });
    // An edit made while a push is under way keeps its own stamp and stays unpushed.
    const edited = await store.putRegisterEntry({
      ...(await store.getRegisterEntry(hans.id))!,
      label: "Hans (rettet her)",
    });
    await store.adoptStamps(
      [{ id: hans.id, kind: "register", updatedAt: later(hubStamp, 200_000) }],
      new Map([[hans.id, later(hubStamp, 120_000)]]),
    );
    expect((await store.getRegisterEntry(hans.id))?.updatedAt).toBe(edited.updatedAt);
    expect((await store.unpushedRegister()).map((e) => e.label)).toEqual(["Hans (rettet her)"]);
    // A hub that refused it is not offered it again; the next version a hub sends replaces it.
    await store.settleOwnEdits({ incidents: [], register: [hans.id] });
    expect(await store.unpushedRegister()).toEqual([]);
    const third = await store.mergeRegisterEntry({
      ...edited,
      label: "Hans (rettet der)",
      updatedAt: later(edited.updatedAt, 600_000),
    });
    expect(third.writtenHere).toBe(true);
    // A contact that came from a hub and was never touched here: no flag.
    const anne = {
      id: "01JB8ZK3QX9V2M4N6P8R0T2W52",
      label: "Anne",
      createdAt: hans.createdAt,
      createdOnDevice: "01JEJ00000000000000000B0X1",
      updatedAt: hans.updatedAt,
    };
    expect(await store.mergeRegisterEntry(anne)).toEqual({
      outcome: "accepted",
      replaced: null,
      writtenHere: false,
    });
    const newer = await store.mergeRegisterEntry({
      ...anne,
      label: "Anne A.",
      updatedAt: later(anne.updatedAt, 60_000),
    });
    expect(newer).toMatchObject({ outcome: "accepted", writtenHere: false });
    store.close();
  });

  it("a device's own incident edits follow the same rule (P5-16): unpushed wins, the hub's stamp is taken, then stamps decide", async () => {
    const store = await openTestStore({ deviceId: "01JB8ZK3QX9V2M4N6P8R0T2W4Y" });
    const later = (iso: string, ms: number) => new Date(Date.parse(iso) + ms).toISOString();
    const incident = await store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    expect((await store.unpushedIncidents()).map((i) => i.id)).toEqual([incident.id]);
    const theirs = { ...incident, name: "Strømsvigt Nord" };
    expect(
      await store.mergeIncident({ ...theirs, updatedAt: later(incident.updatedAt, 60_000) }),
    ).toBe("known");
    expect((await store.getIncident(incident.id))?.name).toBe("Strømsvigt");
    const hubStamp = later(incident.updatedAt, 5_000);
    await store.adoptStamps(
      [{ id: incident.id, kind: "incident", updatedAt: hubStamp }],
      new Map([[incident.id, incident.updatedAt]]),
    );
    expect((await store.getIncident(incident.id))?.updatedAt).toBe(hubStamp);
    expect(await store.unpushedIncidents()).toEqual([]);
    // Pushed: a version before the hub's stamp is known, a later one replaces.
    expect(await store.mergeIncident({ ...theirs, updatedAt: later(hubStamp, -1) })).toBe("known");
    expect(await store.mergeIncident({ ...theirs, updatedAt: later(hubStamp, 1) })).toBe(
      "accepted",
    );
    expect((await store.getIncident(incident.id))?.name).toBe("Strømsvigt Nord");
    // Every own edit settled at once (the hub moved to another association, P5-15).
    await store.putIncident({ ...(await store.getIncident(incident.id))!, name: "Tredje" });
    expect(await store.unpushedIncidents()).toHaveLength(1);
    await store.settleOwnEdits(null);
    expect(await store.unpushedIncidents()).toEqual([]);
    store.close();
  });

  it("the export carries the devices the hub listed, in the contract's shape, and validates", async () => {
    const walkthrough = loadWalkthrough();
    const store = await openTestStore({ deviceId: walkthrough.deviceId });
    await store.importEnvelope(walkthrough);
    expect(await store.devices()).toEqual([]);
    expect((await store.exportEnvelope()).devices).toBeUndefined();
    const key = { kty: "EC" as const, crv: "P-256" as const, x: "a".repeat(43), y: "b".repeat(43) };
    const older = {
      kty: "EC" as const,
      crv: "P-256" as const,
      x: "c".repeat(43),
      y: "d".repeat(43),
    };
    await store.mergeDevices([
      { deviceId: walkthrough.deviceId, name: "Thomas' laptop", role: "staff", publicKey: older },
      { deviceId: "01JEJ00000000000000000B0X1", name: "gvf", role: "hub", publicKey: key },
    ]);
    // A later row for the same device replaces the held one (a re-enrolment moved the key).
    await store.mergeDevices([
      {
        deviceId: walkthrough.deviceId,
        name: "Thomas' laptop",
        role: "staff",
        publicKey: key,
        previousKeys: [{ ...older, validUntil: "2026-12-12T10:00:00.000Z" }],
        revoked: false,
      },
    ]);
    const devices = await store.devices();
    expect(devices.map((d) => d.deviceId)).toEqual([
      walkthrough.deviceId,
      "01JEJ00000000000000000B0X1",
    ]);
    // The previous key comes with the moment a hub stops taking new entries signed with it
    // (P5-10); the export carries it as the hub gave it.
    expect(devices[0]?.previousKeys).toEqual([
      { ...older, validUntil: "2026-12-12T10:00:00.000Z" },
    ]);
    const exported = await store.exportEnvelope();
    expect(validateEnvelope(exported)).toBe(true);
    expect(exported.devices).toEqual(devices);
    // A scoped export carries them too (the keys belong to the file, not to an incident).
    expect((await store.exportEnvelope({ drill: true })).devices).toEqual(devices);
    store.close();
  });
});

describe("print time in meta (P1-04)", () => {
  it("the last print time is null until recorded and moves only when recorded", async () => {
    const store = await openTestStore();
    expect(await store.lastPrintAt()).toBeNull();
    await store.appendEntry(note("x"));
    expect(await store.lastPrintAt()).toBeNull();
    await store.recordPrint("2026-10-29T10:00:00.000Z");
    expect(await store.lastPrintAt()).toBe("2026-10-29T10:00:00.000Z");
    await store.recordPrint("2026-10-29T11:00:00.000Z");
    expect(await store.lastPrintAt()).toBe("2026-10-29T11:00:00.000Z");
    // The counter is untouched by the other meta key.
    expect(await store.lastDeviceSeq()).toBe(1);
    store.close();
  });
});
