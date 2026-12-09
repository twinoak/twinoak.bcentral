// One undelivered rule (P5-17, docs/open-questions.md 4.6): contract/fixtures/undelivered.json
// is one journal and the list that must be derived from it. This test reads it, and so does
// the hub's (hub/BCentral.Hub.Tests/DeriveTests.cs); a rule that changes on one side fails on
// the other.

import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import { handoffReason } from "./handoff.ts";
import { isMessageHandedOver, undeliveredItems } from "./journalView.ts";
import { validateEnvelope } from "./schema.ts";
import { statusOf } from "./status.ts";
import type { Envelope, JournalEntry } from "./types.ts";

interface Fixture {
  handoffReasons: Record<string, string>;
  journal: Envelope;
  undelivered: {
    counterpartyId: string;
    items: { messageId: string; text: string; status: string; givenUp: boolean }[];
  }[];
  handedOver: string[];
}

const fixture = JSON.parse(
  readFileSync(new URL("../../../contract/fixtures/undelivered.json", import.meta.url), "utf8"),
) as Fixture;

function derived(entries: readonly JournalEntry[]): Fixture["undelivered"] {
  return [...undeliveredItems(entries)].map(([counterpartyId, items]) => ({
    counterpartyId,
    items: items.map((item) => ({
      messageId: item.message.id,
      text: item.text,
      status: item.status,
      givenUp: item.givenUp,
    })),
  }));
}

describe("the shared undelivered fixture", () => {
  it("is a journal of the contract, and its handoff reasons are the app's", () => {
    expect(validateEnvelope(fixture.journal)).toBe(true);
    expect(fixture.handoffReasons).toEqual({
      courier: handoffReason("courier"),
      phone: handoffReason("phone"),
      verbal: handoffReason("verbal"),
    });
  });

  it("gives the list it states: a message handed over has left it, a retried one is back", () => {
    expect(derived(fixture.journal.entries)).toEqual(fixture.undelivered);
    expect(derived([...fixture.journal.entries].reverse())).toEqual(fixture.undelivered);
  });

  it("what Retry all skips is exactly the handed-over messages, and they are still given up", () => {
    const entries = fixture.journal.entries;
    expect(fixture.handedOver.length).toBeGreaterThan(0);
    const skipped = entries
      .filter((entry) => entry.type === "message_out" && isMessageHandedOver(entries, entry))
      .map((entry) => entry.id);
    expect(skipped.sort()).toEqual([...fixture.handedOver].sort());
    for (const id of fixture.handedOver) {
      const message = entries.find((entry) => entry.id === id);
      expect(message === undefined ? null : statusOf(entries, message)).toBe("given_up");
    }
    // Every given-up message the fixture lists is one Retry all still takes.
    for (const group of fixture.undelivered) {
      for (const item of group.items.filter((each) => each.givenUp)) {
        const message = entries.find((entry) => entry.id === item.messageId);
        expect(message !== undefined && isMessageHandedOver(entries, message)).toBe(false);
      }
    }
  });
});
