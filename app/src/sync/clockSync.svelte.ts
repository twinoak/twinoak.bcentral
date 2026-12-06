// The client's clock from the hub (P4-15, contract/sync-protocol.md "Time"): when the hub this
// browser talks to says its own clockTrust is `ntp` (chrony on the box has a synchronised
// source — an NTP server, or the companion's GNSS clock), the browser measures the offset
// between this PC's clock and the hub's off the Date header of /auth/me (sync/hubTime) and
// takes its clock from there: lib/clock.svelte.ts stamps every entry ntp with that offset, and
// nothing is asked of the operator. A hub that says `unknown` changes nothing — the operator's
// confirmation rule stands. Measured again every CLOCK_RECALIBRATE_MS and whenever the active
// hub changes; a measurement that fails leaves the last one in force.
//
// A factory over an injected hubTime, me() and clock so the tests run against a hub in memory.

import { CLOCK_RECALIBRATE_MS } from "../lib/board.ts";
import type { Me } from "./auth.svelte.ts";
import type { HubTime } from "./hubTime.svelte.ts";

export interface ClockSyncDeps {
  hubTime: HubTime;
  // /auth/me of the hub as the auth state holds it, or null before a session.
  me: (origin: string) => Me | null;
  // lib/clock.svelte.ts markClockSynced: the clock is the hub's from here on.
  markSynced: (offsetMs: number) => void;
  now: () => number;
  log?: (line: string) => void;
}

export interface ClockSync {
  // The origin the clock was last taken from, or null.
  syncedOrigin(): string | null;
  // When it was last measured (this PC's clock), or null.
  measuredAt(): number | null;
  // Called with the active hub whenever a round has landed (sync/index.ts, every second): takes
  // the clock from the hub when it says ntp and the last measurement is old or from another hub.
  // True when a measurement was taken this call.
  follow(origin: string | null): Promise<boolean>;
}

export function createClockSync(deps: ClockSyncDeps): ClockSync {
  let syncedOrigin: string | null = $state(null);
  let measuredAt: number | null = $state(null);
  let measuring = false;

  async function follow(origin: string | null): Promise<boolean> {
    if (origin === null || measuring) {
      return false;
    }
    const me = deps.me(origin);
    if (me === null || me.clockTrust !== "ntp") {
      return false;
    }
    const due =
      syncedOrigin !== origin ||
      measuredAt === null ||
      deps.now() - measuredAt >= CLOCK_RECALIBRATE_MS;
    if (!due) {
      return false;
    }
    measuring = true;
    try {
      if (!(await deps.hubTime.calibrate(origin))) {
        return false;
      }
      const offset = deps.hubTime.offsetMs();
      if (offset === null) {
        return false;
      }
      deps.markSynced(offset);
      syncedOrigin = origin;
      measuredAt = deps.now();
      deps.log?.(`clock: taken from ${origin} (hub clockTrust ntp), offset ${offset} ms`);
      return true;
    } finally {
      measuring = false;
    }
  }

  return {
    syncedOrigin: () => syncedOrigin,
    measuredAt: () => measuredAt,
    follow,
  };
}
