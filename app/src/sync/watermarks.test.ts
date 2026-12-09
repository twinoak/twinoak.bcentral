import { describe, expect, it } from "vitest";
import { openTestStore } from "../test-support/testStore.ts";
import {
  emptyWatermarks,
  laterOf,
  loadWatermarks,
  parseWatermarks,
  saveWatermarks,
} from "./watermarks.ts";

describe("watermarks per hub", () => {
  it("start empty for a hub never met", async () => {
    const store = await openTestStore();
    expect(await loadWatermarks(store, "https://gvf.box.bcentral.dk")).toEqual(emptyWatermarks());
  });

  it("are kept per origin: the box's and the internet hub's never mix", async () => {
    const store = await openTestStore();
    await saveWatermarks(store, "https://gvf.box.bcentral.dk", {
      devices: { A: 11, B: 2 },
      registerSince: "2026-10-28T18:05:00Z",
      incidentsSince: "2026-10-28T18:00:00Z",
      devicesSince: null,
      pushedSince: null,
      lastEventId: 1042,
      hubId: "01JEJ00000000000000000B0X1",
      associationId: "01JEJ00000000000000000GVF1",
    });
    const box = await loadWatermarks(store, "https://gvf.box.bcentral.dk");
    expect(box.devices).toEqual({ A: 11, B: 2 });
    expect(box.lastEventId).toBe(1042);
    // Which hub the marks describe and under which association (P5-15).
    expect(box.hubId).toBe("01JEJ00000000000000000B0X1");
    expect(box.associationId).toBe("01JEJ00000000000000000GVF1");
    expect(await loadWatermarks(store, "https://hub.bcentral.dk")).toEqual(emptyWatermarks());
  });

  it("reads damaged or foreign values as empty, field by field", () => {
    expect(parseWatermarks("{not json")).toEqual(emptyWatermarks());
    expect(parseWatermarks('{"devices":{"A":-1,"B":"3","C":4},"lastEventId":"x"}')).toEqual({
      ...emptyWatermarks(),
      devices: { C: 4 },
    });
  });

  it("laterOf picks the later instant and treats null as the earliest", () => {
    expect(laterOf(null, "2026-10-28T18:00:00Z")).toBe("2026-10-28T18:00:00Z");
    expect(laterOf("2026-10-28T18:05:00Z", "2026-10-28T18:00:00Z")).toBe("2026-10-28T18:05:00Z");
    expect(laterOf("2026-10-28T18:00:00Z", "2026-10-28T18:05:00Z")).toBe("2026-10-28T18:05:00Z");
    expect(laterOf(null, null)).toBeNull();
  });
});
