// The status column's rule (P3-03; two slots since P4-00) over the contract walkthrough and
// one fixture per state: every radio message has two slots, sent · delivered, each the shape
// and tint the design names, with the tooltip sentence lib/journalText.ts gives it; a batch's
// counts; no time anywhere but in a tooltip. A message by phone, courier or verbal has no
// chain and no slots (P3-07).

import { describe, expect, it } from "vitest";
import { setLanguage } from "../i18n/index.svelte.ts";
import { buildTimeline, statusStrip, type StripItem } from "../store/journalView.ts";
import { messageViews } from "../store/handoverView.ts";
import type { JournalEntry } from "../store/types.ts";
import { loadWalkthrough } from "../test-support/walkthrough.ts";
import { countSlotText, formatShortTime, slotText, stripText } from "./journalText.ts";
import { countSlots, SLOT_NAMES, statusSlots, type Slot } from "./statusSlots.ts";

setLanguage("en");

// The localised short time, as the tooltip shows it (the test machine's zone and locale).
function clock(timestamp: string): string {
  return formatShortTime(timestamp);
}

const walkthrough = loadWalkthrough();
const INCIDENT = "01JB8ZK3QX9V2M4N6P8R0T2W4Z";
const DEVICE = "01JB8ZK3QX9V2M4N6P8R0T2W4Y";
const MESSAGE = "01JB8ZK3QX9V2M4N6P8R0T3S00";

let seq = 300;

function at(minute: number, second = 0): string {
  return `2026-10-28T20:${String(minute).padStart(2, "0")}:${String(second).padStart(2, "0")}Z`;
}

function change(to: JournalEntry["newStatus"], timestamp: string, text?: string): JournalEntry {
  seq += 1;
  return {
    id: `01JB8ZK3QX9V2M4N6P8R0T3${seq.toString(32).toUpperCase().padStart(3, "0")}`,
    incidentId: INCIDENT,
    deviceId: DEVICE,
    deviceSeq: seq,
    timestamp,
    clockTrust: "manual",
    operator: "Thomas",
    type: "status_change",
    refersTo: MESSAGE,
    newStatus: to,
    text,
  };
}

// A radio message's slots from its chain, as the screen derives them: statusStrip over the
// status_change entries, then the rule.
function slotsOf(chain: readonly JournalEntry[]): Slot[] {
  return statusSlots(statusStrip(chain));
}

function shapes(slots: readonly Slot[]): string[] {
  return slots.map((slot) => `${slot.shape} ${slot.tint}`);
}

function titles(slots: readonly Slot[], inflight: string | null = null): string[] {
  return slots.map((slot) => slotText(slot, inflight));
}

describe("one slot per state of the chain", () => {
  it("the column is two slots, sent and delivered: delivered is the end of the chain", () => {
    expect([...SLOT_NAMES]).toEqual(["sent", "delivered"]);
  });

  it("pending: two hollow circles, 'not yet' each; the in-flight words on the sent slot while the outbox holds it", () => {
    const slots = slotsOf([]);
    expect(slots.map((slot) => slot.name)).toEqual([...SLOT_NAMES]);
    expect(shapes(slots)).toEqual(["hollow neutral", "hollow neutral"]);
    expect(titles(slots)).toEqual(["Not yet sent", "Not yet delivered"]);
    expect(titles(slots, "attempt 1/3, sending")[0]).toBe("Not yet sent: attempt 1/3, sending");
    expect(titles(slots, "attempt 1/3, sending")[1]).toBe("Not yet delivered");
  });

  it("sent, the receipt still out: filled, then the clock in the delivered slot with the attempt", () => {
    const slots = slotsOf([change("sent", at(1, 2))]);
    expect(shapes(slots)).toEqual(["filled ok", "clock warn"]);
    expect(titles(slots)).toEqual([`Sent ${clock(at(1, 2))}`, "Not yet delivered: waiting"]);
    const resent = slotsOf([
      change("sent", at(1, 2)),
      change("sent", at(1, 20), "attempt 2/3"),
      change("sent", at(1, 38), "attempt 3/3"),
    ]);
    expect(shapes(resent)).toEqual(["filled ok", "clock warn"]);
    expect(resent[1]?.attempt).toBe("attempt 3/3");
    expect(titles(resent)[1]).toBe("Not yet delivered: waiting (attempt 3/3)");
    // While the outbox holds the message its own progress text is the detail.
    expect(titles(resent, "attempt 3/3, waiting for the receipt")[1]).toBe(
      "Not yet delivered: attempt 3/3, waiting for the receipt",
    );
    // The time of the first attempt is the sent time, as on the strip.
    expect(resent[0]?.at).toBe(at(1, 2));
  });

  it("delivered: two filled circles — the message is at the recipient's radio, nothing more is waited for", () => {
    const slots = slotsOf([change("sent", at(1, 2)), change("delivered", at(1, 9))]);
    expect(shapes(slots)).toEqual(["filled ok", "filled ok"]);
    expect(titles(slots)).toEqual([`Sent ${clock(at(1, 2))}`, `Delivered ${clock(at(1, 9))}`]);
    expect(slots.some((slot) => slot.shape === "clock")).toBe(false);
  });

  it("given up after the attempts: the cross in the delivered slot with the reason, sent stays filled", () => {
    const slots = slotsOf([
      change("sent", at(1, 2)),
      change("sent", at(1, 20), "attempt 2/3"),
      change("given_up", at(1, 40), "no ack after 3 attempts"),
    ]);
    expect(shapes(slots)).toEqual(["filled ok", "cross danger"]);
    expect(titles(slots)).toEqual([
      `Sent ${clock(at(1, 2))}`,
      `Given up ${clock(at(1, 40))} · no ack after 3 attempts`,
    ]);
    expect(slots[1]?.at).toBe(at(1, 40));
  });

  it("given up before anything was sent (no radio, or by hand in the paused queue): the cross in the sent slot", () => {
    const slots = slotsOf([change("given_up", at(1, 1), "no radio connected")]);
    expect(shapes(slots)).toEqual(["cross danger", "hollow neutral"]);
    expect(titles(slots)).toEqual([
      `Given up ${clock(at(1, 1))} · no radio connected`,
      "Not yet delivered",
    ]);
  });

  it("a manual retry after given up reads the new run: the cross is gone", () => {
    const slots = slotsOf([
      change("sent", at(1, 2)),
      change("given_up", at(1, 40), "no ack"),
      change("sent", at(5)),
      change("delivered", at(5, 3)),
    ]);
    expect(shapes(slots)).toEqual(["filled ok", "filled ok"]);
  });

  it("given up by hand on a radio message: the same symbol, the reason as the slot's text", () => {
    const givenUp = slotsOf([change("sent", at(10)), change("given_up", at(12), "intet svar")]);
    expect(shapes(givenUp)).toEqual(["filled ok", "cross danger"]);
    expect(titles(givenUp)[1]).toBe(`Given up ${clock(at(12))} · intet svar`);
    // A given-up without a reason (none from the radio either): the sentence alone.
    const bare = slotsOf([change("sent", at(10)), change("given_up", at(12))]);
    expect(titles(bare)[1]).toBe(`Given up ${clock(at(12))}`);
    // A slot is its name, shape, tint, time, text and attempt — nothing about who set it.
    expect(Object.keys(givenUp[0] ?? {}).sort()).toEqual([
      "at",
      "attempt",
      "name",
      "shape",
      "text",
      "tint",
    ]);
  });

  it("the four shapes are four, and the tints never tell two shapes apart on their own", () => {
    const all = [
      ...slotsOf([]),
      ...slotsOf([change("sent", at(1))]),
      ...slotsOf([change("sent", at(1)), change("delivered", at(2))]),
      ...slotsOf([change("given_up", at(1))]),
    ];
    const seen = new Map<string, string>();
    for (const slot of all) {
      const tint = seen.get(slot.shape);
      expect(tint === undefined || tint === slot.tint).toBe(true);
      seen.set(slot.shape, slot.tint);
    }
    expect([...seen.keys()].sort()).toEqual(["clock", "cross", "filled", "hollow"]);
  });
});

describe("the walkthrough and the batch", () => {
  it("renders the walkthrough's radio message with the two slots, delivered; its courier record has no chain and no slots (P3-07)", () => {
    const views = messageViews(buildTimeline(walkthrough.entries));
    expect(views).toHaveLength(2);
    const viewOf = (id: string) => views.find((candidate) => candidate.entry.id === id);
    const order1 = viewOf("01JB8ZK3QX9V2M4N6P8R0T2W51");
    const courier2 = viewOf("01JB8ZK3QX9V2M4N6P8R0T2W59");
    expect(order1?.status).toBe("delivered");
    const slots = statusSlots(order1?.strip ?? []);
    expect(slots.map((slot) => slot.name)).toEqual(["sent", "delivered"]);
    expect(shapes(slots)).toEqual(["filled ok", "filled ok"]);
    expect(titles(slots)).toEqual([
      `Sent ${clock("2026-10-28T19:00:02Z")}`,
      `Delivered ${clock("2026-10-28T19:00:09Z")}`,
    ]);
    // The screen renders the column only while the status is not null; the courier record
    // has nothing to render.
    expect(courier2?.entry.transport).toBe("courier");
    expect(courier2?.status).toBeNull();
    expect(courier2?.strip).toEqual([]);
    expect(courier2?.history).toEqual([]);
  });

  it("a batch row counts per slot, in the done tint only when every recipient is there", () => {
    const counts = countSlots({ total: 25, pending: 0, sent: 25, delivered: 23, givenUp: 1 });
    expect(counts).toEqual([
      { name: "sent", n: 25, total: 25, tint: "ok" },
      { name: "delivered", n: 23, total: 25, tint: "neutral" },
    ]);
    expect(counts.map(countSlotText)).toEqual(["25 of 25 sent", "23 of 25 delivered"]);
    const nothing = countSlots({ total: 3, pending: 3, sent: 0, delivered: 0, givenUp: 0 });
    expect(nothing.map((slot) => `${slot.n}/${slot.total} ${slot.tint}`)).toEqual([
      "0/3 neutral",
      "0/3 neutral",
    ]);
  });

  it("the strip's words keep their times for print", () => {
    const item: StripItem = { kind: "delivered", at: at(1, 9), attempt: null, text: null };
    expect(stripText(item, null)).toBe(`delivered ${clock(at(1, 9))}`);
    expect(clock(at(1, 9))).not.toBe("");
    const givenUp: StripItem = { kind: "given_up", at: at(40), attempt: null, text: "no ack" };
    expect(stripText(givenUp, null)).toBe(`given up ${clock(at(40))}`);
  });
});
