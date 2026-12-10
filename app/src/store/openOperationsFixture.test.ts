// One rule for which operation is "the" open one (P5-27, docs/open-questions.md 4.39):
// contract/fixtures/open-operations.json is a list of cases — a journal, the open operations in
// the rule's order with the time each has been open since, and the one to pick. This test reads
// it, and so does the hub's (hub/BCentral.Hub.Tests/DeriveTests.cs); a rule that changes on one
// side fails on the other. The board's pick and the store's own read are held to the same cases.

import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import { pickBoardIncident } from "../lib/board.ts";
import { openTestStore } from "../test-support/testStore.ts";
import {
  OneOpenOperationError,
  createIncident,
  incidentStateOf,
  openIncidents,
  openOperations,
  openOperationsOf,
  type OpenOperation,
} from "./incidents.ts";
import { validateEnvelope } from "./schema.ts";
import type { Envelope } from "./types.ts";

interface Case {
  name: string;
  why: string;
  journal: Envelope;
  open: { id: string; openSince: string }[];
  pick: string | null;
}

const fixture = JSON.parse(
  readFileSync(new URL("../../../contract/fixtures/open-operations.json", import.meta.url), "utf8"),
) as { cases: Case[] };

// Ids in order, and the times as instants: the fixture's spelling of a time is not the rule.
function stated(open: readonly OpenOperation[]): { id: string; openSince: number }[] {
  return open.map((each) => ({ id: each.incident.id, openSince: Date.parse(each.openSince) }));
}

function expected(each: Case): { id: string; openSince: number }[] {
  return each.open.map((open) => ({ id: open.id, openSince: Date.parse(open.openSince) }));
}

describe("the shared cases of more than one open operation (P5-27)", () => {
  it("are the six the contract names", () => {
    expect(fixture.cases.map((each) => each.name)).toEqual([
      "none open",
      "one open",
      "two never closed",
      "one reopened after the other was created",
      "equal times",
      "three open",
    ]);
  });

  for (const each of fixture.cases) {
    describe(each.name, () => {
      const { incidents, entries } = each.journal;

      it("is a journal of the contract", () => {
        expect(validateEnvelope(each.journal)).toBe(true);
      });

      it("gives the open operations it states, whatever the order read", () => {
        expect(stated(openOperationsOf(incidents, entries))).toEqual(expected(each));
        expect(stated(openOperationsOf([...incidents].reverse(), [...entries].reverse()))).toEqual(
          expected(each),
        );
        // Open by this rule is open by the status chain, and nothing else is.
        const openIds = new Set(each.open.map((open) => open.id));
        for (const incident of incidents) {
          expect(incidentStateOf(entries, incident.id)).toBe(
            openIds.has(incident.id) ? "open" : "closed",
          );
        }
      });

      it("the board shows the one it picks", () => {
        const open = openOperationsOf(incidents, entries);
        expect(pickBoardIncident(open)?.id ?? null).toBe(each.pick);
        expect(pickBoardIncident([...open].reverse())?.id ?? null).toBe(each.pick);
      });

      it("the store reads the same, and Create names the one it picks", async () => {
        const store = await openTestStore();
        await store.importEnvelope(each.journal);
        expect(stated(await openOperations(store))).toEqual(expected(each));
        expect((await openIncidents(store)).map((incident) => incident.id)).toEqual(
          each.open.map((open) => open.id),
        );
        if (each.pick !== null) {
          const refused = await createIncident(store, {
            name: "En til",
            createdBy: "Thomas",
          }).catch((error: unknown) => error);
          expect(refused).toBeInstanceOf(OneOpenOperationError);
          expect((refused as OneOpenOperationError).open.id).toBe(each.pick);
          expect(Date.parse((refused as OneOpenOperationError).openSince)).toBe(
            Date.parse(each.open[0]?.openSince ?? ""),
          );
          // Nothing was made, and nothing was closed or merged.
          expect(await store.allIncidents()).toHaveLength(incidents.length);
          expect(await store.allEntries()).toHaveLength(entries.length);
        }
        store.close();
      });
    });
  }
});
