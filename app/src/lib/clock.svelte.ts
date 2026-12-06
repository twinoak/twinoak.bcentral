// How far this device's clock can be trusted right now (contract: clockTrust). Session state,
// never persisted: a browser restart is a new session, so the operator confirms again.
//
//   ntp      the clock has been taken from the hub this session (P4-15): the hub said its own
//            clockTrust is ntp — chrony on the box has a synchronised source, an NTP server or the
//            companion's GNSS clock — and the offset between this PC and the hub was read off the
//            Date header of /auth/me (sync/clockSync.svelte.ts). Every reading of now() is this
//            PC's clock plus that offset.
//   manual   the operator has confirmed in settings that the PC's clock is correct.
//   unknown  neither.

import type { ClockReading, ClockTrust } from "../store/types.ts";

let trust: ClockTrust = $state("unknown");
// Hub minus this PC, in ms; zero until the clock has been taken from the hub.
let offsetMs = $state(0);

export function clockTrust(): ClockTrust {
  return trust;
}

export function clockOffsetMs(): number {
  return offsetMs;
}

// The settings control "the clock on this PC is correct". Unticking goes back to unknown.
// A clock already taken from the hub is not downgraded by hand.
export function setClockConfirmed(confirmed: boolean): void {
  if (trust === "ntp") {
    return;
  }
  trust = confirmed ? "manual" : "unknown";
}

// The clock has been checked against the hub's this session: from now on every reading is this
// PC's clock plus `hubOffsetMs`, stamped ntp. Called again on every re-measurement.
export function markClockSynced(hubOffsetMs = 0): void {
  trust = "ntp";
  offsetMs = hubOffsetMs;
}

// The time as the journal should see it, in ms since the epoch.
export function nowMs(): number {
  return Date.now() + offsetMs;
}

// What every write to the journal is stamped with.
export function now(): ClockReading {
  return { timestamp: new Date(nowMs()).toISOString(), clockTrust: trust };
}
