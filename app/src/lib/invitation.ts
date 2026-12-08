// The invitation popover's countdown (P4-06, "Let someone in"): a code is valid five minutes
// from minting (contract: Invitation.expiresAt); the popover shows what is left and says when
// it is gone; and the minutes to wait when the hub makes no code (P5-03). Pure.

import { HubRequestError } from "../sync/hubClient.ts";

export const INVITATION_MINUTES = 5;

export interface Countdown {
  // Whole seconds left, 0 once expired.
  seconds: number;
  // "4:59", "0:07", "0:00".
  text: string;
  expired: boolean;
}

export function countdown(expiresAt: string, nowMs: number): Countdown {
  const left = Math.max(0, Math.floor((Date.parse(expiresAt) - nowMs) / 1000));
  const minutes = Math.floor(left / 60);
  const seconds = left % 60;
  return {
    seconds: left,
    text: `${minutes}:${String(seconds).padStart(2, "0")}`,
    expired: left === 0,
  };
}

// The whole minutes until the hub makes a code again, when it refused with 429
// `invitations_paused` — the cap on open codes, or the pause after wrong guesses: the code is the
// same for both — and null for any other failure.
export function pausedMinutes(failure: unknown): number | null {
  if (!(failure instanceof HubRequestError) || failure.code !== "invitations_paused") {
    return null;
  }
  const seconds = failure.details["retryAfterSeconds"];
  return Math.max(1, Math.ceil((typeof seconds === "number" ? seconds : 60) / 60));
}

// What "for this device" offers (P5-10): the devices a code can re-enrol under their own id —
// staff devices that are not revoked, never the one minting — by name. A code gives the staff
// role, so an admin device or a hub is not on the list (the hub refuses it: role_not_claimable).
export interface InvitableDevice {
  deviceId: string;
  name: string;
  role: string;
  revoked: boolean;
}

export function invitableDevices<T extends InvitableDevice>(
  devices: readonly T[],
  ownDeviceId: string,
): T[] {
  return devices
    .filter((device) => device.role === "staff" && !device.revoked)
    .filter((device) => device.deviceId !== ownDeviceId)
    .sort((a, b) =>
      a.name === b.name ? (a.deviceId < b.deviceId ? -1 : 1) : a.name < b.name ? -1 : 1,
    );
}

// The code as it is read across the table: "483 920".
export function spacedCode(code: string): string {
  return code.length === 6 ? `${code.slice(0, 3)} ${code.slice(3)}` : code;
}
