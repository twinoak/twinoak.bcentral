// The point the operator stands in (P4-14): a session filter with the compose default that
// follows it, both gone when the incident changes.

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { fakeStorage } from "../test-support/fakeStorage.ts";

const POINT = { id: "01JB8ZK3QX9V2M4N6P8R0T2W60", title: "Peter med pumpe til nr 4 — tilbage?" };
const OTHER = "01JB8ZK3QX9V2M4N6P8R0T2W70";

async function load() {
  vi.resetModules();
  const incident = await import("./currentIncident.svelte.ts");
  const filter = await import("./pointFilter.svelte.ts");
  return { ...incident, ...filter };
}

describe("the point filter", () => {
  beforeEach(() => {
    vi.stubGlobal("localStorage", fakeStorage());
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("starts on All with no point used", async () => {
    const { pointFilter, lastUsedPointId } = await load();
    expect(pointFilter()).toBeNull();
    expect(lastUsedPointId()).toBeNull();
  });

  it("selecting a point filters and becomes the compose default; All keeps the default", async () => {
    const { setPointFilter, clearPointFilter, pointFilter, lastUsedPointId } = await load();
    setPointFilter(POINT);
    expect(pointFilter()).toEqual(POINT);
    expect(lastUsedPointId()).toBe(POINT.id);
    clearPointFilter();
    expect(pointFilter()).toBeNull();
    expect(lastUsedPointId()).toBe(POINT.id);
    setPointFilter(null);
    expect(pointFilter()).toBeNull();
  });

  it("a send or a record with a point makes it the default; with none, the default is none", async () => {
    const { noteUsedPoint, lastUsedPointId } = await load();
    noteUsedPoint(OTHER);
    expect(lastUsedPointId()).toBe(OTHER);
    noteUsedPoint(null);
    expect(lastUsedPointId()).toBeNull();
    noteUsedPoint(OTHER);
    noteUsedPoint("");
    expect(lastUsedPointId()).toBeNull();
    noteUsedPoint(undefined);
    expect(lastUsedPointId()).toBeNull();
  });

  it("an incident change clears the filter and the default: a point belongs to its incident", async () => {
    const { setPointFilter, setCurrentIncidentId, pointFilter, lastUsedPointId } = await load();
    setPointFilter(POINT);
    setCurrentIncidentId("01JB8ZK3QX9V2M4N6P8R0T2W4Z");
    expect(pointFilter()).toBeNull();
    expect(lastUsedPointId()).toBeNull();
  });
});
