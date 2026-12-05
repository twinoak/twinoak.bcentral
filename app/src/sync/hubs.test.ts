import { describe, expect, it } from "vitest";
import {
  backoffMs,
  FAILURE_WINDOW_MS,
  FAILURES_TO_UNREACHABLE,
  higherHubs,
  hubList,
  isUnreachable,
  nextHub,
  normalizeOrigin,
  PROBE_INTERVAL_MS,
  recordFailure,
  type HubLink,
} from "./hubs.ts";

const BOX = "https://gvf.box.bcentral.dk";
const NET = "https://hub.bcentral.dk";
const announced: HubLink[] = [
  { url: BOX, role: "box", name: "gvf", hubId: "01JEJ00000000000000000B0X1" },
  { url: NET + "/", role: "internet", name: "hub", hubId: "01JEJ00000000000000000N3T1" },
];

describe("the hub list", () => {
  it("is the own origin first, then the announced hubs, then the additional ones, no repeats", () => {
    const list = hubList(BOX, announced, ["https://spare.example.org", BOX, NET]);
    expect(list.map((hub) => hub.origin)).toEqual([BOX, NET, "https://spare.example.org"]);
    expect(list[0]).toEqual({ origin: BOX, role: "box", name: "gvf" });
    expect(list[1]).toEqual({ origin: NET, role: "internet", name: "hub" });
    expect(list[2]).toEqual({ origin: "https://spare.example.org", role: null, name: null });
  });

  it("keeps the own origin first even when the hub announces another order", () => {
    const list = hubList(NET, announced, []);
    expect(list.map((hub) => hub.origin)).toEqual([NET, BOX]);
    expect(list[0]?.role).toBe("internet");
  });

  it("drops what is not an http(s) origin and keeps the origin alone", () => {
    expect(normalizeOrigin("https://gvf.box.bcentral.dk/#/journal")).toBe(BOX);
    expect(normalizeOrigin("ftp://x")).toBeNull();
    expect(normalizeOrigin("not a url")).toBeNull();
    expect(hubList(BOX, [], ["not a url", "javascript:alert(1)"]).map((h) => h.origin)).toEqual([
      BOX,
    ]);
  });

  it("knows the hubs above the active one and the next one below", () => {
    const list = hubList(BOX, announced, ["https://spare.example.org"]);
    expect(higherHubs(list, BOX)).toEqual([]);
    expect(higherHubs(list, "https://spare.example.org").map((h) => h.origin)).toEqual([BOX, NET]);
    expect(nextHub(list, null)?.origin).toBe(BOX);
    expect(nextHub(list, BOX)?.origin).toBe(NET);
    expect(nextHub(list, "https://spare.example.org")).toBeNull();
    expect(nextHub(list, "https://gone.example")?.origin).toBe(BOX);
  });
});

describe("the failover rule", () => {
  it("3 failed attempts within 30 s make a hub unreachable; older failures fall out", () => {
    expect(FAILURES_TO_UNREACHABLE).toBe(3);
    expect(FAILURE_WINDOW_MS).toBe(30_000);
    expect(PROBE_INTERVAL_MS).toBe(30_000);
    let failures: number[] = [];
    failures = recordFailure(failures, 0);
    failures = recordFailure(failures, 1_000);
    expect(isUnreachable(failures, 1_000)).toBe(false);
    failures = recordFailure(failures, 2_000);
    expect(isUnreachable(failures, 2_000)).toBe(true);
    // Thirty seconds later the first two are out of the window.
    expect(isUnreachable(failures, 31_000)).toBe(false);
    expect(recordFailure(failures, 31_000)).toEqual([2_000, 31_000]);
  });

  it("backs off 1, 2, 4 … seconds and caps at 30", () => {
    expect(backoffMs(1)).toBe(1_000);
    expect(backoffMs(2)).toBe(2_000);
    expect(backoffMs(3)).toBe(4_000);
    expect(backoffMs(6)).toBe(30_000);
    expect(backoffMs(20)).toBe(30_000);
  });
});
