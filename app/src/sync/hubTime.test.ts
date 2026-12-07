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

  it("takes the offset off a heartbeat's `at` against this PC's clock at arrival (P5-01), with no request", () => {
    const requests: string[] = [];
    const lines: string[] = [];
    const time = createHubTime({
      now: () => 0,
      fetch: async (input) => {
        requests.push(input);
        return answer({});
      },
      log: (line) => lines.push(line),
    });
    // The hub is 90 s ahead of this PC; the heartbeat arrives when the PC reads 19:00:00.250.
    const arrived = Date.parse("2026-10-28T19:00:00.250Z");
    expect(time.heartbeat("https://hub.bcentral.dk", "2026-10-28T19:01:30.250Z", arrived)).toBe(
      true,
    );
    expect(time.offsetMs()).toBe(90_000);
    expect(time.origin()).toBe("https://hub.bcentral.dk");
    expect(time.calibratedAt()).toBe(arrived);
    expect(time.now(arrived + 1_000)).toBe(arrived + 91_000);
    // The next heartbeat replaces it (the PC's clock was set meanwhile: 2 s behind now).
    expect(
      time.heartbeat("https://hub.bcentral.dk", "2026-10-28T19:01:45.000Z", arrived + 12_750),
    ).toBe(true);
    expect(time.offsetMs()).toBe(92_000);
    // An `at` that is no time is dropped and the last offset stands.
    expect(time.heartbeat("https://hub.bcentral.dk", "soon", arrived + 30_000)).toBe(false);
    expect(time.offsetMs()).toBe(92_000);
    expect(lines).toHaveLength(1);
    expect(requests).toEqual([]);
  });
});
