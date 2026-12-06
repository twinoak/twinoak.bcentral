import { describe, expect, it } from "vitest";
import { openTestStore } from "../test-support/testStore.ts";
import { loadWalkthrough } from "../test-support/walkthrough.ts";
import {
  IncidentStateError,
  OneOpenOperationError,
  closeIncident,
  createIncident,
  incidentStateOf,
  isDrill,
  openIncidents,
  reopenIncident,
  splitByDrill,
} from "./incidents.ts";
import type { Incident } from "./types.ts";

describe("drills (P1-05)", () => {
  const [walkthroughIncident] = loadWalkthrough().incidents as [Incident];
  function incident(n: number, drill?: boolean): Incident {
    return {
      ...walkthroughIncident,
      id: `01JB8ZK3QX9V2M4N6P8R0T2X${String(n).padStart(2, "0")}`,
      name: `incident ${n}`,
      createdAt: `2026-10-28T1${n}:00:00Z`,
      drill,
    };
  }

  it("isDrill is true only for drill: true; absent, false and no incident are real", () => {
    expect(isDrill(incident(1, true))).toBe(true);
    expect(isDrill(incident(1, false))).toBe(false);
    expect(isDrill(incident(1))).toBe(false);
    expect(isDrill(null)).toBe(false);
    expect(isDrill(undefined)).toBe(false);
  });

  it("splitByDrill puts drills under their own heading, each list newest first", () => {
    const list = [incident(1), incident(2, true), incident(3, false), incident(4, true)];
    const { real, drills } = splitByDrill(list);
    expect(real.map((i) => i.name)).toEqual(["incident 3", "incident 1"]);
    expect(drills.map((i) => i.name)).toEqual(["incident 4", "incident 2"]);
    expect(splitByDrill([])).toEqual({ real: [], drills: [] });
  });
});

describe("incident state", () => {
  it("is open with no status change, closed after closed, open again after reopened", async () => {
    const store = await openTestStore();
    const incident = await store.createIncident({ name: "Øvelse", createdBy: "Thomas" });
    expect(incidentStateOf(await store.entriesForIncident(incident.id), incident.id)).toBe("open");
    expect(await store.isIncidentOpen(incident.id)).toBe(true);

    const closed = await closeIncident(store, incident, {
      operator: "Anne",
      text: " Strømmen tilbage 20:52 ",
    });
    expect(closed).toMatchObject({
      type: "status_change",
      refersTo: incident.id,
      incidentId: incident.id,
      newStatus: "closed",
      text: "Strømmen tilbage 20:52",
      operator: "Anne",
    });
    expect(closed.counterpartyId).toBeUndefined();
    expect(incidentStateOf(await store.entriesForIncident(incident.id), incident.id)).toBe(
      "closed",
    );
    expect(await store.isIncidentOpen(incident.id)).toBe(false);

    const reopened = await reopenIncident(store, incident, { operator: "Anne", text: "" });
    expect(reopened.newStatus).toBe("reopened");
    expect(reopened.text).toBeUndefined();
    expect(incidentStateOf(await store.entriesForIncident(incident.id), incident.id)).toBe("open");
    expect(await store.isIncidentOpen(incident.id)).toBe(true);
    store.close();
  });

  it("refuses to close a closed incident or reopen an open one", async () => {
    const store = await openTestStore();
    const incident = await store.createIncident({ name: "Øvelse", createdBy: "Thomas" });
    await expect(reopenIncident(store, incident, { operator: "Anne" })).rejects.toBeInstanceOf(
      IncidentStateError,
    );
    await closeIncident(store, incident, { operator: "Anne" });
    await expect(closeIncident(store, incident, { operator: "Anne" })).rejects.toBeInstanceOf(
      IncidentStateError,
    );
    expect((await store.entriesForIncident(incident.id)).length).toBe(1);
    store.close();
  });

  it("reads the walkthrough's incident as closed", () => {
    const { entries, incidents } = loadWalkthrough();
    expect(incidentStateOf(entries, incidents[0]?.id ?? "")).toBe("closed");
    expect(incidentStateOf(entries, "01JB8ZK3QX9V2M4N6P8R0T2X00")).toBe("open");
  });
});

describe("one operation open at a time (P4-14)", () => {
  it("a second operation cannot be created while one is open; closing the first lets the next through", async () => {
    const store = await openTestStore();
    const first = await createIncident(store, { name: "Strømsvigt", createdBy: "Thomas" });
    expect(await openIncidents(store)).toEqual([first]);
    const refused = await createIncident(store, {
      name: "Træ over vejen",
      createdBy: "Thomas",
    }).catch((error: unknown) => error);
    expect(refused).toBeInstanceOf(OneOpenOperationError);
    expect(refused).toBeInstanceOf(IncidentStateError);
    expect((refused as OneOpenOperationError).open).toEqual(first);
    expect((refused as Error).message).toContain("close the current operation first");
    expect(await store.allIncidents()).toHaveLength(1);

    await closeIncident(store, first, { operator: "Thomas", text: "Strømmen tilbage" });
    expect(await openIncidents(store)).toEqual([]);
    const second = await createIncident(store, { name: "Træ over vejen", createdBy: "Thomas" });
    expect(await openIncidents(store)).toEqual([second]);
    expect(await store.allIncidents()).toHaveLength(2);
    store.close();
  });

  it("a closed operation cannot be reopened while another is open; a drill counts too", async () => {
    const store = await openTestStore();
    const first = await createIncident(store, { name: "Strømsvigt", createdBy: "Thomas" });
    await closeIncident(store, first, { operator: "Thomas" });
    const drill = await createIncident(store, { name: "Øvelse", createdBy: "Thomas", drill: true });
    await expect(reopenIncident(store, first, { operator: "Thomas" })).rejects.toBeInstanceOf(
      OneOpenOperationError,
    );
    await expect(
      createIncident(store, { name: "En til", createdBy: "Thomas" }),
    ).rejects.toBeInstanceOf(OneOpenOperationError);
    await closeIncident(store, drill, { operator: "Thomas" });
    const reopened = await reopenIncident(store, first, { operator: "Thomas" });
    expect(reopened.newStatus).toBe("reopened");
    expect((await openIncidents(store)).map((incident) => incident.id)).toEqual([first.id]);
    store.close();
  });

  it("openIncidents lists the open ones newest first; the walkthrough's closed one is not among them", async () => {
    const store = await openTestStore();
    await store.importEnvelope(loadWalkthrough());
    expect(await openIncidents(store)).toEqual([]);
    const next = await createIncident(store, { name: "Næste", createdBy: "Thomas" });
    expect((await openIncidents(store)).map((incident) => incident.id)).toEqual([next.id]);
    store.close();
  });
});
