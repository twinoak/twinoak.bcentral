// The box's time as this browser reads it (P4-13): the projector PC's clock is not trusted, so
// the board's clock is this PC's clock plus the offset read off the `Date` header of the hub's
// answer to `GET /auth/me` (lib/board.ts offsetFromDateHeader). Calibrated when the board opens
// and the stream is live, again every CLOCK_RECALIBRATE_MS and on every reconnect; until the
// first answer the clock is the PC's and the board says so. Rune state, so the clock re-renders
// on a calibration; a factory over an injected fetch and clock, so the tests run without a hub.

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

  return {
    offsetMs: () => offsetMs,
    origin: () => origin,
    calibratedAt: () => calibratedAt,
    now: (nowMs) => nowMs + (offsetMs ?? 0),
    calibrate,
    reset: () => {
      offsetMs = null;
      origin = null;
      calibratedAt = null;
    },
  };
}
