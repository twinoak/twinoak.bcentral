// The box's time off `/auth/me` (P4-13), against a fetch in memory: the offset from the Date
// header, the fallback to this PC's clock before a calibration and when the hub does not
// answer or sends no Date, and the reset.

import { describe, expect, it } from "vitest";
import { createHubTime } from "./hubTime.svelte.ts";

function answer(headers: Record<string, string>): Response {
  return new Response("{}", { status: 200, headers });
}

describe("the hub's time", () => {
  it("is this PC's clock until the hub's Date header has been read", async () => {
    let clock = 1_000_000;
    const requests: string[] = [];
    const time = createHubTime({
      now: () => clock,
      fetch: async (input) => {
        requests.push(input);
        // The hub is an hour ahead of the PC; the request takes 400 ms.
        clock += 400;
        return answer({ Date: new Date(1_000_000 + 3_600_000 + 200).toUTCString() });
      },
    });
    expect(time.offsetMs()).toBeNull();
    expect(time.now(5)).toBe(5);
    expect(await time.calibrate("https://gvf.box.bcentral.dk/")).toBe(true);
    expect(requests).toEqual(["https://gvf.box.bcentral.dk/auth/me"]);
    expect(time.origin()).toBe("https://gvf.box.bcentral.dk/");
    expect(time.calibratedAt()).toBe(1_000_400);
    // The header is whole seconds (…:00 + 200 ms reads as :00); its middle is +500 against the
    // request's midpoint at +200.
    expect(time.offsetMs()).toBe(3_600_000 + 500 - 200);
    expect(time.now(1_000_400)).toBe(1_000_400 + 3_600_000 + 300);
    time.reset();
    expect(time.offsetMs()).toBeNull();
    expect(time.now(7)).toBe(7);
  });

  it("keeps the PC's clock when the hub does not answer or sends no Date", async () => {
    const lines: string[] = [];
    const silent = createHubTime({
      now: () => 0,
      fetch: async () => {
        throw new TypeError("failed to fetch");
      },
      log: (line) => lines.push(line),
    });
    expect(await silent.calibrate("http://box")).toBe(false);
    expect(silent.offsetMs()).toBeNull();
    const dateless = createHubTime({
      now: () => 0,
      fetch: async () => answer({}),
      log: (line) => lines.push(line),
    });
    expect(await dateless.calibrate("http://box")).toBe(false);
    expect(dateless.offsetMs()).toBeNull();
    expect(lines).toHaveLength(2);
  });
});
