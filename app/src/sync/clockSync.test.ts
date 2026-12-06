// The client's clock from the hub (P4-15) against a hub in memory: a box whose /auth/me says
// clockTrust ntp hands the browser its time (the offset off the Date header of /auth/me) and the
// journal's clock turns ntp with nothing confirmed; a hub that says unknown changes nothing; the
// measurement is repeated every CLOCK_RECALIBRATE_MS and on a change of hub, not in between.

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { CLOCK_RECALIBRATE_MS } from "../lib/board.ts";
import { FakeHub, STAFF_PASSWORD } from "../test-support/fakeHub.ts";
import { BOX, NET, syncRig, type SyncRig } from "../test-support/syncRig.ts";
import { createClockSync, type ClockSync } from "./clockSync.svelte.ts";
import { createHubTime } from "./hubTime.svelte.ts";

const START = Date.parse("2026-10-28T19:00:00Z");

describe("the clock from the hub", () => {
  let rig: SyncRig;
  let synced: { offsetMs: number }[];
  let clockSync: ClockSync;

  beforeEach(async () => {
    vi.useFakeTimers({
      toFake: ["setTimeout", "clearTimeout", "setInterval", "clearInterval", "Date"],
    });
    vi.setSystemTime(START);
    rig = await syncRig();
    synced = [];
    const hubTime = createHubTime({
      fetch: rig.browser.fetch(),
      now: () => Date.now(),
      log: (line) => rig.log.push(line),
    });
    clockSync = createClockSync({
      hubTime,
      me: (origin) => rig.auth.me(origin),
      markSynced: (offsetMs) => synced.push({ offsetMs }),
      now: () => Date.now(),
      log: (line) => rig.log.push(line),
    });
  });

  afterEach(async () => {
    await rig.settle();
    rig.store.close();
    vi.useRealTimers();
  });

  it("a hub that says ntp hands the browser its clock; measured once per period", async () => {
    // The box's clock is 40 s ahead of this PC's.
    rig.box.now = () => Date.now() + 40_000;
    rig.box.clockTrust = "ntp";
    await rig.auth.start();
    await rig.enrol();
    expect(rig.auth.me(BOX)?.clockTrust).toBe("ntp");

    expect(await clockSync.follow(BOX)).toBe(true);
    // The header is whole seconds (:40 at +0 ms), its second taken at its middle: +500.
    expect(synced).toEqual([{ offsetMs: 40_500 }]);
    expect(clockSync.syncedOrigin()).toBe(BOX);
    expect(clockSync.measuredAt()).toBe(START);
    expect(rig.log.some((line) => line.startsWith(`clock: taken from ${BOX}`))).toBe(true);

    // Called every second by the app: nothing until the period has passed.
    vi.setSystemTime(START + CLOCK_RECALIBRATE_MS - 1);
    expect(await clockSync.follow(BOX)).toBe(false);
    expect(synced).toHaveLength(1);
    vi.setSystemTime(START + CLOCK_RECALIBRATE_MS);
    expect(await clockSync.follow(BOX)).toBe(true);
    expect(synced).toHaveLength(2);
    expect(synced[1]!.offsetMs).toBe(40_500);
  });

  it("a hub that says unknown changes nothing", async () => {
    await rig.auth.start();
    await rig.enrol();
    expect(rig.auth.me(BOX)?.clockTrust).toBe("unknown");
    expect(await clockSync.follow(BOX)).toBe(false);
    expect(synced).toEqual([]);
    expect(clockSync.syncedOrigin()).toBeNull();
    // No hub, no session: nothing either.
    expect(await clockSync.follow(null)).toBe(false);
    expect(await clockSync.follow(NET)).toBe(false);
  });

  it("a change of hub measures again at once; a hub that stops answering keeps the last measurement", async () => {
    rig.box.clockTrust = "ntp";
    rig.net.clockTrust = "ntp";
    rig.net.now = () => Date.now() - 3_000;
    await rig.auth.start();
    await rig.enrol();
    expect(await clockSync.follow(BOX)).toBe(true);
    expect(synced).toEqual([{ offsetMs: 500 }]);

    // Failover to the internet hub: after a peer round it knows the device; the password once,
    // a session there, then the clock is measured against it.
    FakeHub.peerSync(rig.box, rig.net);
    expect(await rig.auth.ensureSession(NET)).toBe("password");
    expect(await rig.auth.loginWithPassword(STAFF_PASSWORD)).toBe(true);
    expect(await clockSync.follow(NET)).toBe(true);
    expect(synced).toEqual([{ offsetMs: 500 }, { offsetMs: -2_500 }]);
    expect(clockSync.syncedOrigin()).toBe(NET);

    // Back on the box, which has gone quiet by the time the period is up: the measurement
    // fails and the last one stands; the next call tries again.
    expect(await clockSync.follow(BOX)).toBe(true);
    expect(synced).toHaveLength(3);
    vi.setSystemTime(START + CLOCK_RECALIBRATE_MS);
    rig.box.reachable = false;
    expect(await clockSync.follow(BOX)).toBe(false);
    expect(synced).toHaveLength(3);
    expect(clockSync.measuredAt()).toBe(START);
    rig.box.reachable = true;
    expect(await clockSync.follow(BOX)).toBe(true);
    expect(synced).toHaveLength(4);
  });
});
