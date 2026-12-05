import { describe, expect, it } from "vitest";
import { openTestStore, uniqueDatabaseName } from "../test-support/testStore.ts";
import { MAX_TEXT_LEN } from "../radio/serial.ts";
import {
  BatchComposeError,
  DRILL_PREFIX,
  EmptyMessageError,
  MANUAL_STATUSES,
  MAX_MESSAGE_BYTES,
  ManualStatusError,
  MessageTooLongError,
  REPLY_SNIPPET_LENGTH,
  RecipientError,
  ReplyTargetError,
  StatusChainError,
  appendStatusChange,
  byteLength,
  composeBatch,
  composeMeshMessage,
  composeMessage,
  composeText,
  messagePrefix,
  plainText,
  previewText,
  recordManualStatus,
  replySnippet,
} from "./outgoing.ts";
import { ValidationError } from "./schema.ts";
import type { JournalStore } from "./journalStore.ts";

const INCIDENT = "01JB8ZK3QX9V2M4N6P8R0T2W4Z";
const HANS = "01JB8ZK3QX9V2M4N6P8R0T2W50";
const PETER = "01JB8ZK3QX9V2M4N6P8R0T2W70";

function compose(store: JournalStore, body: string, counterpartyId = HANS, transport: "mesh" | "courier" | "phone" | "verbal" = "mesh") {
  return composeMessage(store, { incidentId: INCIDENT, operator: "Thomas", counterpartyId, transport, body });
}

// A body of exactly `total` bytes of ASCII.
function bodyOfBytes(total: number): string {
  return "x".repeat(total);
}

describe("the text as typed and the byte limit (text protocol v2)", () => {
  it("agrees with the radio layer on 160 bytes", () => {
    expect(MAX_MESSAGE_BYTES).toBe(160);
    expect(MAX_MESSAGE_BYTES).toBe(MAX_TEXT_LEN);
  });

  it("counts bytes of UTF-8, not characters", () => {
    expect(byteLength("abc")).toBe(3);
    expect(byteLength("æøå")).toBe(6);
    expect(byteLength("")).toBe(0);
  });

  it("puts nothing in front of the text in a real incident: no number, no marker", () => {
    expect(messagePrefix(false)).toBe("");
    expect(composeText("Meld status for Nørregade")).toBe("Meld status for Nørregade");
    expect(composeText("  kør til nr 4 \n")).toBe("kør til nr 4");
    // A text that starts with what used to be a number is just the text.
    expect(composeText("#12 er på plads")).toBe("#12 er på plads");
    expect(composeText("R1")).toBe("R1");
  });

  it("refuses an empty body", () => {
    expect(() => composeText("")).toThrow(EmptyMessageError);
    expect(() => composeText("   \n")).toThrow(EmptyMessageError);
  });

  it("a plain record's text is the body trimmed, with no prefix and no limit (P3-07)", () => {
    expect(plainText("  Pumpe på vej med Peter på cykel \n")).toBe("Pumpe på vej med Peter på cykel");
    expect(plainText("x".repeat(500))).toBe("x".repeat(500));
    expect(() => plainText("   ")).toThrow(EmptyMessageError);
  });

  it("sends exactly 160 bytes and refuses 161", () => {
    expect(byteLength(composeText(bodyOfBytes(160)))).toBe(160);
    expect(() => composeText(bodyOfBytes(161))).toThrow(MessageTooLongError);
    try {
      composeText(bodyOfBytes(161));
    } catch (error) {
      expect((error as MessageTooLongError).bytes).toBe(161);
    }
    // Danish letters count double: 80 "æ" = 160 bytes; 81 is 162.
    expect(byteLength(composeText("æ".repeat(80)))).toBe(160);
    expect(() => composeText("æ".repeat(81))).toThrow(MessageTooLongError);
  });

  it("previews the bytes and whether it may be sent; the same for every recipient", () => {
    expect(previewText("hej")).toEqual({ prefix: "", bytes: 3, empty: false, tooLong: false });
    expect(previewText("")).toEqual({ prefix: "", bytes: 0, empty: true, tooLong: false });
    expect(previewText("  ")).toEqual({ prefix: "", bytes: 0, empty: true, tooLong: false });
    expect(previewText(bodyOfBytes(160)).tooLong).toBe(false);
    expect(previewText(bodyOfBytes(161)).tooLong).toBe(true);
    expect(previewText(bodyOfBytes(161)).bytes).toBe(161);
  });
});

describe("drill mode: the ØVELSE prefix (P1-05)", () => {
  // "ØVELSE " is 8 bytes of UTF-8 (Ø is two), so a drill leaves 8 bytes less for the text.
  const DRILL_BYTES = 8;

  it("the on-air prefix is the Danish word, untranslated, the one thing put in front of the text", () => {
    expect(DRILL_PREFIX).toBe("ØVELSE ");
    expect(byteLength(DRILL_PREFIX)).toBe(DRILL_BYTES);
    expect(messagePrefix(true)).toBe("ØVELSE ");
    expect(composeText("Kør til Nørregade 4", true)).toBe("ØVELSE Kør til Nørregade 4");
    expect(composeText("Kør til Nørregade 4")).toBe("Kør til Nørregade 4");
    expect(composeText("  Meld status \n", true)).toBe("ØVELSE Meld status");
  });

  it("the counter includes the prefix: 160 bytes in all, 161 refused", () => {
    const body = bodyOfBytes(160 - DRILL_BYTES);
    expect(byteLength(composeText(body, true))).toBe(160);
    expect(() => composeText(`${body}x`, true)).toThrow(MessageTooLongError);
    // The same body is fine in a real incident, with room to spare.
    expect(byteLength(composeText(`${body}x`))).toBe(153);
    // A body that fills 160 on its own is 8 bytes over once the drill prefix is in front.
    expect(() => composeText(bodyOfBytes(160), true)).toThrow(MessageTooLongError);
    try {
      composeText(bodyOfBytes(160), true);
    } catch (error) {
      expect((error as MessageTooLongError).bytes).toBe(168);
    }
  });

  it("the preview shows the prefix and counts it", () => {
    // 8 (ØVELSE ) + 3 (hej).
    expect(previewText("hej", true)).toEqual({
      prefix: "ØVELSE ",
      bytes: 11,
      empty: false,
      tooLong: false,
    });
    expect(previewText("hej")).toEqual({ prefix: "", bytes: 3, empty: false, tooLong: false });
    expect(previewText(bodyOfBytes(160), true).tooLong).toBe(true);
    expect(previewText(bodyOfBytes(160)).tooLong).toBe(false);
    expect(previewText(bodyOfBytes(160 - DRILL_BYTES), true).tooLong).toBe(false);
  });

  it("a radio message in a drill incident is stored as 'ØVELSE …'; a real incident's as typed; a record by hand never has the prefix (P3-07)", async () => {
    const store = await openTestStore();
    const drill = await store.createIncident({ name: "Øvelse 2. november", createdBy: "Thomas", drill: true });
    const real = await store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    const first = await composeMessage(store, {
      incidentId: drill.id,
      operator: "Thomas",
      counterpartyId: HANS,
      transport: "mesh",
      body: "Meld status",
    });
    expect(first.message.text).toBe("ØVELSE Meld status");
    const second = await composeMessage(store, {
      incidentId: drill.id,
      operator: "Thomas",
      counterpartyId: HANS,
      transport: "mesh",
      body: "Kør til nr 4",
    });
    expect(second.message.text).toBe("ØVELSE Kør til nr 4");
    // A message by phone, courier or verbal is a plain record in a drill too: the prefix is
    // for the phones that read the air.
    for (const transport of ["courier", "phone", "verbal"] as const) {
      const { message } = await composeMessage(store, {
        incidentId: drill.id,
        operator: "Thomas",
        counterpartyId: HANS,
        transport,
        body: "Meld status",
      });
      expect(message.text).toBe("Meld status");
      expect(message.transport).toBe(transport);
    }
    const { message: plain } = await composeMessage(store, {
      incidentId: real.id,
      operator: "Thomas",
      counterpartyId: HANS,
      transport: "mesh",
      body: "Meld status",
    });
    expect(plain.text).toBe("Meld status");
    // An incident the store does not know is not a drill.
    const { message: unknown } = await compose(store, "Meld status", PETER);
    expect(unknown.text).toBe("Meld status");
    store.close();
  });

  it("the store path refuses 161 bytes with the prefix and stores nothing", async () => {
    const store = await openTestStore();
    const drill = await store.createIncident({ name: "Øvelse", createdBy: "Thomas", drill: true });
    const body = bodyOfBytes(160);
    await expect(
      composeMessage(store, { incidentId: drill.id, operator: "Thomas", counterpartyId: HANS, transport: "mesh", body }),
    ).rejects.toBeInstanceOf(MessageTooLongError);
    expect(await store.allEntries()).toEqual([]);
    const { message } = await composeMessage(store, {
      incidentId: drill.id,
      operator: "Thomas",
      counterpartyId: HANS,
      transport: "mesh",
      body: body.slice(DRILL_BYTES),
    });
    expect(byteLength(message.text ?? "")).toBe(160);
    expect(message.text?.startsWith("ØVELSE ")).toBe(true);
    store.close();
  });

  it("a send-to-all in a drill prefixes every recipient's message", async () => {
    const store = await openTestStore();
    const drill = await store.createIncident({ name: "Øvelse", createdBy: "Thomas", drill: true });
    const batch = await composeBatch(store, {
      incidentId: drill.id,
      operator: "Thomas",
      counterpartyIds: [HANS, PETER],
      body: "Meld status",
    });
    expect(batch.map((c) => c.message.text)).toEqual(["ØVELSE Meld status", "ØVELSE Meld status"]);
    expect(new Set(batch.map((c) => c.message.batchId)).size).toBe(1);
    store.close();
  });
});

describe("composeBatch (send to all, P0-08)", () => {
  const ANNE = "01JB8ZK3QX9V2M4N6P8R0T2W90";
  const ULID = /^[0-9A-HJKMNP-TV-Z]{26}$/;

  it("stores one mesh message_out per recipient with the same text, all pending, all with one batchId", async () => {
    const store = await openTestStore();
    await compose(store, "earlier", HANS);
    await compose(store, "earlier", HANS);
    const batch = await composeBatch(store, {
      incidentId: INCIDENT,
      operator: "Thomas",
      counterpartyIds: [HANS, PETER, ANNE],
      body: " Meld status ",
    });
    expect(batch.map((c) => [c.message.counterpartyId, c.message.text])).toEqual([
      [HANS, "Meld status"],
      [PETER, "Meld status"],
      [ANNE, "Meld status"],
    ]);
    const batchId = batch[0]?.message.batchId ?? "";
    expect(batchId).toMatch(ULID);
    for (const { message } of batch) {
      expect(message.transport).toBe("mesh");
      expect(message.batchId).toBe(batchId);
      expect(await store.statusOf(message.id)).toBe("pending");
    }
    // Nothing but the messages themselves: no pending status change (P1-01).
    const all = await store.allEntries();
    expect(all).toHaveLength(5);
    expect(all.filter((e) => e.type === "message_out")).toHaveLength(5);
    // The two single sends before the batch have no batchId; a second batch gets its own.
    expect(all.filter((e) => e.batchId === undefined)).toHaveLength(2);
    const second = await composeBatch(store, {
      incidentId: INCIDENT,
      operator: "Thomas",
      counterpartyIds: [HANS, PETER],
      body: "igen",
    });
    expect(second[0]?.message.batchId).toMatch(ULID);
    expect(second[0]?.message.batchId).not.toBe(batchId);
    expect(second[1]?.message.batchId).toBe(second[0]?.message.batchId);
    store.close();
  });

  it("refuses a repeated or empty recipient list before writing anything", async () => {
    const store = await openTestStore();
    await expect(
      composeBatch(store, { incidentId: INCIDENT, operator: "Thomas", counterpartyIds: [HANS, HANS], body: "x" }),
    ).rejects.toBeInstanceOf(RangeError);
    await expect(
      composeBatch(store, { incidentId: INCIDENT, operator: "Thomas", counterpartyIds: [], body: "x" }),
    ).rejects.toBeInstanceOf(RangeError);
    expect(await store.allEntries()).toEqual([]);
    store.close();
  });

  it("a failure in the middle keeps what was stored and says where it stopped", async () => {
    const store = await openTestStore();
    // A recipient id that is not a ULID: the schema refuses the second message.
    let failure: unknown;
    try {
      await composeBatch(store, {
        incidentId: INCIDENT,
        operator: "Thomas",
        counterpartyIds: [HANS, "not-a-ulid", ANNE],
        body: "Meld status",
      });
    } catch (error) {
      failure = error;
    }
    expect(failure).toBeInstanceOf(BatchComposeError);
    const batchError = failure as BatchComposeError;
    expect(batchError.counterpartyId).toBe("not-a-ulid");
    expect(batchError.cause).toBeInstanceOf(ValidationError);
    expect(batchError.stored.map((c) => c.message.counterpartyId)).toEqual([HANS]);
    expect(await store.statusOf(batchError.stored[0]?.message.id ?? "")).toBe("pending");
    // Nothing for Anne.
    const outs = (await store.allEntries()).filter((e) => e.type === "message_out");
    expect(outs.filter((e) => e.counterpartyId === ANNE)).toHaveLength(0);
    expect(outs).toHaveLength(1);
    store.close();
  });
});

describe("composeMessage", () => {
  it("stores the message_out with the text as typed and nothing else; its status is pending (P1-01)", async () => {
    const store = await openTestStore();
    const { message } = await compose(store, "Meld status for Nørregade");
    expect(message.type).toBe("message_out");
    expect(message.transport).toBe("mesh");
    expect(message.counterpartyId).toBe(HANS);
    expect(message.batchId).toBeUndefined();
    expect(message.text).toBe("Meld status for Nørregade");
    expect(await store.statusOf(message.id)).toBe("pending");
    expect(await store.allEntries()).toEqual([message]);
    expect(await store.entriesReferringTo(message.id)).toEqual([]);
    store.close();
  });

  it("two messages to the same recipient are two entries with the same text, nothing numbered", async () => {
    const store = await openTestStore();
    const a = await compose(store, "Meld status");
    const b = await compose(store, "Meld status");
    const p = await compose(store, "Meld status", PETER);
    expect(a.message.id).not.toBe(b.message.id);
    expect([a.message.text, b.message.text, p.message.text]).toEqual([
      "Meld status",
      "Meld status",
      "Meld status",
    ]);
    expect(Object.keys(a.message).sort()).toEqual([
      "clockTrust",
      "counterpartyId",
      "deviceId",
      "deviceSeq",
      "id",
      "incidentId",
      "operator",
      "text",
      "timestamp",
      "transport",
      "type",
    ]);
    store.close();
  });

  it("survives a restart between two sends", async () => {
    const name = uniqueDatabaseName();
    const first = await openTestStore({ name });
    await compose(first, "one");
    await compose(first, "two");
    first.close();

    const second = await openTestStore({ name });
    const { message } = await compose(second, "three");
    expect(message.text).toBe("three");
    expect(message.deviceSeq).toBe(3);
    second.close();
  });

  it("the store path refuses 161 bytes and leaves the journal untouched", async () => {
    const store = await openTestStore();
    await expect(compose(store, bodyOfBytes(161))).rejects.toBeInstanceOf(MessageTooLongError);
    expect(await store.allEntries()).toEqual([]);
    expect(await store.lastDeviceSeq()).toBe(0);

    const { message } = await compose(store, bodyOfBytes(160));
    expect(byteLength(message.text ?? "")).toBe(160);
    expect(message.deviceSeq).toBe(1);
    store.close();
  });

  it("refuses an empty body before anything is stored", async () => {
    const store = await openTestStore();
    await expect(compose(store, "  ")).rejects.toBeInstanceOf(EmptyMessageError);
    expect(await store.allEntries()).toEqual([]);
    store.close();
  });

  it("a message by phone, courier or verbal is a plain record: no prefix, no status (P3-07)", async () => {
    const store = await openTestStore();
    const { message } = await compose(store, "  Pumpe på vej med Peter på cykel ", HANS, "courier");
    expect(message).toMatchObject({
      type: "message_out",
      transport: "courier",
      counterpartyId: HANS,
      text: "Pumpe på vej med Peter på cykel",
    });
    expect("batchId" in message).toBe(false);
    expect(await store.statusOf(message.id)).toBeNull();
    expect(await store.entriesReferringTo(message.id)).toEqual([]);
    expect(await store.allEntries()).toHaveLength(1);
    // Over the radio's limit is fine by hand: a courier note can be long.
    const { message: long } = await compose(store, "x".repeat(400), HANS, "phone");
    expect(long.text).toBe("x".repeat(400));
    // Empty is refused like a radio message, and nothing is written.
    await expect(compose(store, "  \n", HANS, "verbal")).rejects.toBeInstanceOf(EmptyMessageError);
    expect(await store.allEntries()).toHaveLength(2);
    store.close();
  });

  it("an invalid input is rejected by the schema and stores nothing", async () => {
    const store = await openTestStore();
    await expect(
      composeMessage(store, { incidentId: "not-a-ulid", operator: "Thomas", counterpartyId: HANS, transport: "mesh", body: "x" }),
    ).rejects.toBeInstanceOf(ValidationError);
    expect(await store.allEntries()).toEqual([]);
    store.close();
  });
});

describe("composeMeshMessage (the MeshCore tab, P3-01)", () => {
  async function storeWithHans(): Promise<JournalStore> {
    const store = await openTestStore();
    await store.createRegisterEntry({ publicKey: "7a".repeat(32), label: "Hans", origin: "adhoc" });
    return store;
  }
  const hansId = async (store: JournalStore) => (await store.allRegisterEntries())[0]!.id;

  it("always stores transport mesh, with the text as typed", async () => {
    const store = await storeWithHans();
    const id = await hansId(store);
    const { message } = await composeMeshMessage(store, { incidentId: INCIDENT, operator: "Thomas", counterpartyId: id, body: "Meld status" });
    expect(message).toMatchObject({ type: "message_out", transport: "mesh", counterpartyId: id, text: "Meld status" });
    expect(message.refersTo).toBeUndefined();
    expect(await store.statusOf(message.id)).toBe("pending");
    store.close();
  });

  it("refuses a contact without a radio (P3-06) and an unknown id, and stores nothing", async () => {
    const store = await storeWithHans();
    const grethe = await store.createRegisterEntry({ label: "Grethe", phone: "12 34 56 78" });
    await expect(
      composeMeshMessage(store, { incidentId: INCIDENT, operator: "Thomas", counterpartyId: grethe.id, body: "x" }),
    ).rejects.toBeInstanceOf(RecipientError);
    await expect(
      composeMeshMessage(store, { incidentId: INCIDENT, operator: "Thomas", counterpartyId: PETER, body: "x" }),
    ).rejects.toBeInstanceOf(RecipientError);
    expect(await store.allEntries()).toEqual([]);
    // Given a radio later (edit: key and origin), the same contact is a recipient like any other.
    const withRadio = await store.putRegisterEntry({ ...grethe, publicKey: "7b".repeat(32), origin: "issued" });
    const { message } = await composeMeshMessage(store, { incidentId: INCIDENT, operator: "Thomas", counterpartyId: withRadio.id, body: "x" });
    expect(message.counterpartyId).toBe(grethe.id);
    expect(message.text).toBe("x");
    store.close();
  });

  it("carries refersTo when it answers an incoming message", async () => {
    const store = await storeWithHans();
    const id = await hansId(store);
    const incoming = await store.appendEntry({ incidentId: INCIDENT, operator: "Thomas", type: "message_in", transport: "mesh", counterpartyId: id, text: "Er ved nr 4", dedupeKey: "0".repeat(64) });
    const { message } = await composeMeshMessage(store, { incidentId: INCIDENT, operator: "Thomas", counterpartyId: id, body: "Bliv der", refersTo: incoming.id });
    expect(message.refersTo).toBe(incoming.id);
    expect(message.transport).toBe("mesh");
    store.close();
  });
});

describe("reply from the row (P1-02)", () => {
  const DEDUPE = "18d73efd29124c872895031fd9c2d8c286a29e476c6b7b52e32f35c384e87064";

  async function incoming(store: JournalStore, text: string, transport: "mesh" | "courier" = "mesh") {
    return await store.appendEntry({
      incidentId: INCIDENT,
      operator: "Thomas",
      type: "message_in",
      transport,
      counterpartyId: HANS,
      text,
      dedupeKey: transport === "mesh" ? DEDUPE : undefined,
    });
  }

  it("a reply is a message_out with refersTo = the incoming entry's id", async () => {
    const store = await openTestStore();
    await compose(store, "Meld status for Nørregade");
    const question = await incoming(store, "alle ok, kælder i nr 4 har vand");
    const { message } = await composeMessage(store, {
      incidentId: INCIDENT,
      operator: "Thomas",
      counterpartyId: HANS,
      transport: "mesh",
      body: "Pumpe på vej",
      refersTo: question.id,
    });
    expect(message.type).toBe("message_out");
    expect(message.refersTo).toBe(question.id);
    expect(message.text).toBe("Pumpe på vej");
    expect(message.counterpartyId).toBe(HANS);
    expect(await store.statusOf(message.id)).toBe("pending");
    // The link is on the reply only; the incoming entry is untouched (entries are immutable).
    expect(await store.getEntry(question.id)).toEqual(question);
    expect(await store.entriesReferringTo(question.id)).toEqual([message]);
    store.close();
  });

  it("a courier note is answered by courier when the form says so; the answer is a plain record with the link", async () => {
    const store = await openTestStore();
    const note = await incoming(store, "Kælderen er tør nu", "courier");
    const { message } = await composeMessage(store, {
      incidentId: INCIDENT,
      operator: "Thomas",
      counterpartyId: HANS,
      transport: "courier",
      body: "Tak, kom tilbage til staben",
      refersTo: note.id,
    });
    expect(message.transport).toBe("courier");
    expect(message.refersTo).toBe(note.id);
    expect(message.text).toBe("Tak, kom tilbage til staben");
    store.close();
  });

  it("without refersTo the message carries none (the ✕ dropped the link)", async () => {
    const store = await openTestStore();
    await incoming(store, "hej");
    const { message } = await compose(store, "svar uden kobling");
    expect(message.refersTo).toBeUndefined();
    expect("refersTo" in message).toBe(false);
    store.close();
  });

  it("refuses a reply to an entry that is not a stored message_in, and stores nothing", async () => {
    const store = await openTestStore();
    const { message: order } = await compose(store, "x");
    for (const refersTo of ["01JB8ZK3QX9V2M4N6P8R0T2X00", order.id]) {
      await expect(
        composeMessage(store, {
          incidentId: INCIDENT,
          operator: "Thomas",
          counterpartyId: HANS,
          transport: "mesh",
          body: "y",
          refersTo,
        }),
      ).rejects.toBeInstanceOf(ReplyTargetError);
    }
    expect(await store.allEntries()).toEqual([order]);
    store.close();
  });

  it("the snippet is the first 60 characters with an ellipsis when cut, counted in characters", () => {
    expect(REPLY_SNIPPET_LENGTH).toBe(60);
    expect(replySnippet("alle ok")).toBe("alle ok");
    expect(replySnippet("x".repeat(60))).toBe("x".repeat(60));
    expect(replySnippet("x".repeat(61))).toBe(`${"x".repeat(60)}…`);
    // Danish letters and an emoji are one character each, never split.
    expect(replySnippet("æ".repeat(70))).toBe(`${"æ".repeat(60)}…`);
    expect(replySnippet("😀".repeat(61))).toBe(`${"😀".repeat(60)}…`);
    expect(replySnippet("abcdef", 3)).toBe("abc…");
    expect(replySnippet("")).toBe("");
  });
});

describe("status changes", () => {
  it("appendStatusChange walks the chain and the latest wins", async () => {
    const store = await openTestStore();
    const { message } = await compose(store, "x");
    await appendStatusChange(store, message, "sent");
    expect(await store.statusOf(message.id)).toBe("sent");
    const delivered = await appendStatusChange(store, message, "delivered", "round trip 1234 ms");
    expect(delivered.text).toBe("round trip 1234 ms");
    expect(delivered.operator).toBe("Thomas");
    expect(await store.statusOf(message.id)).toBe("delivered");
    store.close();
  });

  it("a message by phone, courier or verbal has no chain: appendStatusChange throws and writes nothing (P3-07)", async () => {
    const store = await openTestStore();
    for (const transport of ["courier", "phone", "verbal"] as const) {
      const { message } = await compose(store, "Pumpe på vej", HANS, transport);
      const before = await store.lastDeviceSeq();
      for (const status of ["pending", "sent", "delivered", "given_up"] as const) {
        await expect(appendStatusChange(store, message, status, "r")).rejects.toBeInstanceOf(
          StatusChainError,
        );
      }
      expect(await store.lastDeviceSeq()).toBe(before);
      expect(await store.entriesReferringTo(message.id)).toEqual([]);
      expect(await store.statusOf(message.id)).toBeNull();
    }
    // Nor does anything else have one: a note, an incoming message.
    const note = await store.appendEntry({ incidentId: INCIDENT, operator: "Anne", type: "note", text: "n" });
    await expect(appendStatusChange(store, note, "sent")).rejects.toBeInstanceOf(StatusChainError);
    store.close();
  });

  it("the operator cannot give up a message by hand on a non-radio transport: there is nothing to mark (P3-07)", async () => {
    const store = await openTestStore();
    const { message } = await compose(store, "Pumpe på vej", HANS, "courier");
    const before = await store.lastDeviceSeq();
    for (const status of ["sent", "delivered", "given_up"] as const) {
      await expect(
        recordManualStatus(store, message, status, { operator: "Anne", text: "Peter cyklede 19:10" }),
      ).rejects.toBeInstanceOf(ManualStatusError);
    }
    expect(await store.lastDeviceSeq()).toBe(before);
    expect(await store.statusOf(message.id)).toBeNull();
    store.close();
  });

  it("a manual status change needs a reason (P0-07), and the reason is the status change's text", async () => {
    const store = await openTestStore();
    const { message } = await compose(store, "x");
    await appendStatusChange(store, message, "sent");
    const seqBefore = await store.lastDeviceSeq();
    await expect(recordManualStatus(store, message, "given_up", { operator: "Anne", text: "" })).rejects.toBeInstanceOf(
      ManualStatusError,
    );
    await expect(recordManualStatus(store, message, "given_up", { operator: "Anne", text: " \n " })).rejects.toBeInstanceOf(
      ManualStatusError,
    );
    // Nothing was written by the refusals.
    expect(await store.statusOf(message.id)).toBe("sent");
    expect(await store.lastDeviceSeq()).toBe(seqBefore);

    const givenUp = await recordManualStatus(store, message, "given_up", {
      operator: "Anne",
      text: "  browser reloaded mid-send, no receipt  ",
    });
    expect(givenUp.type).toBe("status_change");
    expect(givenUp.refersTo).toBe(message.id);
    expect(givenUp.newStatus).toBe("given_up");
    expect(givenUp.text).toBe("browser reloaded mid-send, no receipt");
    expect(givenUp.operator).toBe("Anne");
    expect(await store.statusOf(message.id)).toBe("given_up");
    store.close();
  });

  it("given up is the one status the operator sets by hand; sent and delivered are the radio's", async () => {
    const store = await openTestStore();
    expect(MANUAL_STATUSES).toEqual(["given_up"]);

    const stuck = await compose(store, "x");
    await appendStatusChange(store, stuck.message, "sent");
    await expect(
      recordManualStatus(store, stuck.message, "delivered", { operator: "Anne", text: "r" }),
    ).rejects.toBeInstanceOf(ManualStatusError);
    await expect(
      recordManualStatus(store, stuck.message, "sent", { operator: "Anne", text: "r" }),
    ).rejects.toBeInstanceOf(ManualStatusError);
    const givenUp = await recordManualStatus(store, stuck.message, "given_up", {
      operator: "Anne",
      text: "browser reloaded mid-send, no receipt",
    });
    expect(givenUp.newStatus).toBe("given_up");
    expect(await store.statusOf(stuck.message.id)).toBe("given_up");

    // A pending message can be given up too (waiting in the paused queue, P3-08), and a
    // given-up one again, with a new reason ("send by courier" writes one, store/handover.ts).
    const waiting = await compose(store, "y");
    await recordManualStatus(store, waiting.message, "given_up", { operator: "Anne", text: "ingen radio" });
    expect(await store.statusOf(waiting.message.id)).toBe("given_up");
    const again = await recordManualStatus(store, waiting.message, "given_up", { operator: "Anne", text: "sent via Courier" });
    expect(again.text).toBe("sent via Courier");
    expect(await store.statusOf(waiting.message.id)).toBe("given_up");
    store.close();
  });

  it("delivered is final (text protocol v2): nothing is set by hand after it", async () => {
    const store = await openTestStore();
    const { message } = await compose(store, "x");
    await appendStatusChange(store, message, "sent");
    await appendStatusChange(store, message, "delivered");
    const before = await store.lastDeviceSeq();
    await expect(
      recordManualStatus(store, message, "given_up", { operator: "Anne", text: "ok" }),
    ).rejects.toBeInstanceOf(ManualStatusError);
    expect(await store.lastDeviceSeq()).toBe(before);
    expect(await store.statusOf(message.id)).toBe("delivered");
    store.close();
  });

  it("refuses a manual status on a non-message and a status that is not manual", async () => {
    const store = await openTestStore();
    const radio = await compose(store, "y");
    for (const status of ["pending", "sent", "delivered", "closed", "reopened"] as const) {
      await expect(
        recordManualStatus(store, radio.message, status, { operator: "Anne", text: "r" }),
      ).rejects.toBeInstanceOf(ManualStatusError);
    }
    const note = await store.appendEntry({ incidentId: INCIDENT, operator: "Anne", type: "note", text: "n" });
    await expect(recordManualStatus(store, note, "sent", { operator: "Anne", text: "r" })).rejects.toBeInstanceOf(
      ManualStatusError,
    );
    expect(await store.statusOf(radio.message.id)).toBe("pending");
    store.close();
  });
});
