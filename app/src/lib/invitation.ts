// The invitation popover's countdown (P4-06, "Let someone in"): a code is valid five minutes
// from minting (contract: Invitation.expiresAt); the popover shows what is left and says when
// it is gone. Pure.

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

// The code as it is read across the table: "483 920".
export function spacedCode(code: string): string {
  return code.length === 6 ? `${code.slice(0, 3)} ${code.slice(3)}` : code;
}
