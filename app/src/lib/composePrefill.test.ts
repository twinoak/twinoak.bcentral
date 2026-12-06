// Which tab an action opens, and with what (P3-01): Reply on a mesh incoming → MeshCore with
// the sender; Reply on a courier (phone, verbal) incoming → New record as an outgoing
// message on the same transport to the sender; "send by courier" on a given-up message →
// New record as a courier message with the original's body, the original to get the reason.

import { describe, expect, it } from "vitest";
import { loadWalkthrough } from "../test-support/walkthrough.ts";
import type { JournalEntry } from "../store/types.ts";
import { PrefillError, courierPrefill, replyPrefill } from "./composePrefill.ts";

const INCIDENT = "01JB8ZK3QX9V2M4N6P8R0T2W4Z";
const HANS = "01JB8ZK3QX9V2M4N6P8R0T2W50";
const DEVICE = "01JB8ZK3QX9V2M4N6P8R0T2W4Y";

function entry(fields: Partial<JournalEntry> & Pick<JournalEntry, "type">): JournalEntry {
  return {
    id: "01JB8ZK3QX9V2M4N6P8R0T2X10",
    incidentId: INCIDENT,
    deviceId: DEVICE,
    deviceSeq: 99,
    timestamp: "2026-10-28T19:30:00Z",
    clockTrust: "manual",
    operator: "Thomas",
    ...fields,
  };
}

describe("Reply from the row", () => {
  it("a mesh incoming opens MeshCore with the sender as recipient and the entry as the reply target", () => {
    const incoming = loadWalkthrough().entries.find(
      (candidate) => candidate.type === "message_in" && candidate.transport === "mesh",
    )!;
    expect(replyPrefill(incoming)).toEqual({
      tab: "meshcore",
      counterpartyId: HANS,
      replyTo: incoming,
      pointId: null,
    });
  });

  it("a reply defaults to the incoming message's point (P4-14): the walkthrough's tagged message", () => {
    const tagged = loadWalkthrough().entries.find(
      (candidate) => candidate.id === "01JB8ZK3QX9V2M4N6P8R0T2W65",
    )!;
    expect(replyPrefill(tagged).pointId).toBe("01JB8ZK3QX9V2M4N6P8R0T2W60");
    const twoPoints = entry({
      type: "message_in",
      transport: "phone",
      counterpartyId: HANS,
      text: "x",
      pointIds: ["01JB8ZK3QX9V2M4N6P8R0T2W60", "01JB8ZK3QX9V2M4N6P8R0T2W70"],
    });
    expect(replyPrefill(twoPoints).pointId).toBe("01JB8ZK3QX9V2M4N6P8R0T2W60");
  });

  it("a courier incoming opens New record as an outgoing courier message to the sender, replacing nothing", () => {
    const incoming = entry({
      type: "message_in",
      transport: "courier",
      counterpartyId: HANS,
      text: "Kælderen er tør",
    });
    expect(replyPrefill(incoming)).toEqual({
      tab: "record",
      type: "message_out",
      transport: "courier",
      counterpartyId: HANS,
      text: "",
      replyTo: incoming,
      replaces: null,
      pointId: null,
    });
  });

  it("a phone and a verbal incoming keep their transport", () => {
    for (const transport of ["phone", "verbal"] as const) {
      const incoming = entry({ type: "message_in", transport, counterpartyId: HANS, text: "x" });
      expect(replyPrefill(incoming)).toMatchObject({ tab: "record", transport });
    }
  });

  it("refuses anything but an incoming message", () => {
    expect(() => replyPrefill(entry({ type: "note", text: "x" }))).toThrow(PrefillError);
    expect(() =>
      replyPrefill(
        entry({
          type: "message_out",
          transport: "mesh",
          counterpartyId: HANS,
          text: "x",
        }),
      ),
    ).toThrow(PrefillError);
  });
});

describe("send by courier", () => {
  it("opens New record as a courier message to the recipient with the original's text, the original to get the reason", () => {
    const original = entry({
      type: "message_out",
      transport: "mesh",
      counterpartyId: HANS,
      text: "Kør til nr 4",
    });
    expect(courierPrefill(original)).toEqual({
      tab: "record",
      type: "message_out",
      transport: "courier",
      counterpartyId: HANS,
      text: "Kør til nr 4",
      replyTo: null,
      replaces: original,
      pointId: null,
    });
    expect(courierPrefill({ ...original, pointIds: ["01JB8ZK3QX9V2M4N6P8R0T2W60"] }).pointId).toBe(
      "01JB8ZK3QX9V2M4N6P8R0T2W60",
    );
  });

  it("strips the ØVELSE prefix in a drill; the text itself is kept whole", () => {
    const original = entry({
      type: "message_out",
      transport: "mesh",
      counterpartyId: HANS,
      text: "ØVELSE Meld status",
    });
    expect(courierPrefill(original).text).toBe("Meld status");
    expect(
      courierPrefill(
        entry({ type: "message_out", transport: "mesh", counterpartyId: HANS, text: "#3 x" }),
      ).text,
    ).toBe("#3 x");
  });

  it("refuses anything but an outgoing message", () => {
    expect(() =>
      courierPrefill(
        entry({ type: "message_in", transport: "mesh", counterpartyId: HANS, text: "x" }),
      ),
    ).toThrow(PrefillError);
  });
});
