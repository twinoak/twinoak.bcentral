// A hub's time as this browser reads it: this PC's clock plus an offset, from one of two sources.
//
// The board's clock (P4-13; this source since P5-01) is the stream's heartbeat: every 15 s the
// hub says its time (`{"at": …}`, to the millisecond), on whichever hub the stream is on — the
// box or, after a failover, the internet hub — and heartbeat() takes the offset between that and
// this PC's clock at arrival. Nothing is asked for: no request, no re-read timer. The heartbeat
// goes one way, so the offset is late by the time the line took to arrive (milliseconds at the
// table). Until the first heartbeat the clock is the PC's and the board says so.
//
// The journal's clock (P4-15, sync/clockSync.svelte.ts) keeps the contract's rule
// (sync-protocol.md "Time"): the offset off the `Date` header of the hub's answer to
// `GET /auth/me`, by calibrate() (lib/board.ts offsetFromDateHeader), on an instance of its own.
//
// Rune state, so a clock re-renders on a new offset; a factory over an injected fetch and clock,
// so the tests run without a hub.

import { offsetFromDateHeader } from "../lib/board.ts";
import type { FetchLike } from "./hubClient.ts";

export interface HubTimeDeps {
  fetch: FetchLike;
  now: () => number;
  log?: (line: string) => void;
}

export interface HubTime {
  // The offset in ms to add to this PC's clock, or null before the first answer.
  offsetMs(): number | null;
  // The origin the offset was read from, or null.
  origin(): string | null;
  // When the offset was last read (this PC's clock), or null.
  calibratedAt(): number | null;
  // The box's time at this PC's `nowMs`: `nowMs` itself before a calibration.
  now(nowMs: number): number;
  // GET /auth/me on `origin` for its Date header; true when the offset was read.
  calibrate(origin: string): Promise<boolean>;
  // A heartbeat of the stream on `origin`: the hub's `at` and this PC's clock when it arrived;
  // true when the offset was taken (an `at` that is no time is logged and dropped).
  heartbeat(origin: string, at: string, receivedAt: number): boolean;
  reset(): void;
}

export function createHubTime(deps: HubTimeDeps): HubTime {
  let offsetMs: number | null = $state(null);
  let origin: string | null = $state(null);
  let calibratedAt: number | null = $state(null);

  async function calibrate(hubOrigin: string): Promise<boolean> {
    const sentAt = deps.now();
    let response: Response;
    try {
      response = await deps.fetch(`${hubOrigin.replace(/\/+$/, "")}/auth/me`, {
        method: "GET",
        headers: { Accept: "application/json" },
        credentials: "include",
        cache: "no-store",
        signal: AbortSignal.timeout(10_000),
      });
    } catch (error) {
      deps.log?.(`hub time: ${hubOrigin} did not answer: ${String(error)}`);
      return false;
    }
    const receivedAt = deps.now();
    const offset = offsetFromDateHeader(response.headers.get("Date"), sentAt, receivedAt);
    if (offset === null) {
      deps.log?.(`hub time: ${hubOrigin} answered without a Date header`);
      return false;
    }
    offsetMs = offset;
    origin = hubOrigin;
    calibratedAt = receivedAt;
    return true;
  }

  function heartbeat(hubOrigin: string, at: string, receivedAt: number): boolean {
    const hubMs = Date.parse(at);
    if (!Number.isFinite(hubMs)) {
      deps.log?.(`hub time: ${hubOrigin} sent a heartbeat without a time`);
      return false;
    }
    offsetMs = hubMs - receivedAt;
    origin = hubOrigin;
    calibratedAt = receivedAt;
    return true;
  }

  return {
    offsetMs: () => offsetMs,
    origin: () => origin,
    calibratedAt: () => calibratedAt,
    now: (nowMs) => nowMs + (offsetMs ?? 0),
    calibrate,
    heartbeat,
    reset: () => {
      offsetMs = null;
      origin = null;
      calibratedAt = null;
    },
  };
}
