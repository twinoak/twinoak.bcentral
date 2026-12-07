import { describe, expect, it } from "vitest";
import { openTestStore, uniqueDatabaseName } from "../test-support/testStore.ts";
import {
  DRILL_PREFIX,
  EmptyMessageError,
  MANUAL_STATUSES,
  MAX_MESSAGE_BYTES,
  MessageTooLongError,
  REPLY_SNIPPET_LENGTH,
  ReplyTargetError,
  StatusChainError,
  appendStatusChange,
  byteLength,
  composeMessage,
  composeText,
  messagePrefix,
  plainText,
  previewText,
  replySnippet,
} from "./outgoing.ts";
import { ValidationError } from "./schema.ts";
import type { JournalStore } from "./journalStore.ts";

const INCIDENT = "01JB8ZK3QX9V2M4N6P8R0T2W4Z";
const HANS = "01JB8ZK3QX9V2M4N6P8R0T2W50";
const PETER = "01JB8ZK3QX9V2M4N6P8R0T2W70";

function compose(
  store: JournalStore,
  body: string,
  counterpartyId = HANS,
  transport: "mesh" | "courier" | "phone" | "verbal" = "mesh",
) {
  return composeMessage(store, {
    incidentId: INCIDENT,
    operator: "Thomas",
    counterpartyId,
    transport,
    body,
  });
}

// A body of exactly `total` bytes of ASCII.
function bodyOfBytes(total: number): string {
  return "x".repeat(total);
}

describe("the text as typed and the byte limit (text protocol v2)", () => {
  it("counts against the contract's 160 bytes (the hub is the judge, the counter is feedback)", () => {
    expect(MAX_MESSAGE_BYTES).toBe(160);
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
    expect(plainText("  Pumpe på vej med Peter på cykel \n")).toBe(
      "Pumpe på vej med Peter på cykel",
    );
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
    const drill = await store.createIncident({
      name: "Øvelse 2. november",
      createdBy: "Thomas",
      drill: true,
    });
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
      composeMessage(store, {
        incidentId: drill.id,
        operator: "Thomas",
        counterpartyId: HANS,
        transport: "mesh",
        body,
      }),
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
      composeMessage(store, {
        incidentId: "not-a-ulid",
        operator: "Thomas",
        counterpartyId: HANS,
        transport: "mesh",
        body: "x",
      }),
    ).rejects.toBeInstanceOf(ValidationError);
    expect(await store.allEntries()).toEqual([]);
    store.close();
  });
});

describe("reply from the row (P1-02)", () => {
  const DEDUPE = "18d73efd29124c872895031fd9c2d8c286a29e476c6b7b52e32f35c384e87064";

  async function incoming(
    store: JournalStore,
    text: string,
    transport: "mesh" | "courier" = "mesh",
  ) {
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
    const note = await store.appendEntry({
      incidentId: INCIDENT,
      operator: "Anne",
      type: "note",
      text: "n",
    });
    await expect(appendStatusChange(store, note, "sent")).rejects.toBeInstanceOf(StatusChainError);
    store.close();
  });

  it("given up is the one status the operator sets by hand (the hub writes it since P4-06); sent and delivered are the radio's", () => {
    expect(MANUAL_STATUSES).toEqual(["given_up"]);
  });
});
