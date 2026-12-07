// The queue page's "earliest" and its time to drain (P5-03).

import { describe, expect, it } from "vitest";
import type { QueueState } from "../sync/radioTypes.ts";
import { drainMs, earliestMs } from "./queueEstimate.ts";

const NOW = Date.parse("2026-12-07T19:00:00Z");
const queue: QueueState = {
  phase: "gap",
  waiting: ["a", "b", "c"],
  sending: null,
  active: null,
  nextTransmissionAt: "2026-12-07T19:00:04Z",
  gapSeconds: 2.5,
  batches: [],
  errors: {},
};

describe("the queue's estimate", () => {
  it("counts the next transmission and the gaps in front, with a gap that is not whole seconds", () => {
    expect(earliestMs(queue, "a", NOW)).toBe(4_000);
    expect(earliestMs(queue, "b", NOW)).toBe(6_500);
    expect(earliestMs(queue, "c", NOW)).toBe(9_000);
    expect(earliestMs({ ...queue, nextTransmissionAt: null }, "b", NOW)).toBe(2_500);
    expect(earliestMs(queue, "c", NOW + 60_000)).toBe(5_000);
    expect(earliestMs(queue, "gone", NOW)).toBeNull();
    expect(drainMs(queue)).toBe(7_500);
  });

  it("is the hub's own per message when the hub serves one, else as counted", () => {
    const served = { ...queue, earliestAt: { b: "2026-12-07T19:00:30Z", c: "soon" } };
    expect(earliestMs(served, "a", NOW)).toBe(4_000);
    expect(earliestMs(served, "b", NOW)).toBe(30_000);
    expect(earliestMs(served, "b", NOW + 40_000)).toBe(0);
    expect(earliestMs(served, "c", NOW)).toBe(9_000);
  });
});
