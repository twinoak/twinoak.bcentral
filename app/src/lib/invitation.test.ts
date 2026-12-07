import { describe, expect, it } from "vitest";
import { HubRequestError } from "../sync/hubClient.ts";
import { countdown, INVITATION_MINUTES, pausedMinutes, spacedCode } from "./invitation.ts";

const MINTED = Date.parse("2026-10-28T19:00:00Z");
const EXPIRES = "2026-10-28T19:05:00Z";

describe("the invitation countdown", () => {
  it("is five minutes at minting and counts down whole seconds", () => {
    expect(INVITATION_MINUTES).toBe(5);
    expect(countdown(EXPIRES, MINTED)).toEqual({ seconds: 300, text: "5:00", expired: false });
    expect(countdown(EXPIRES, MINTED + 1000)).toEqual({
      seconds: 299,
      text: "4:59",
      expired: false,
    });
    expect(countdown(EXPIRES, MINTED + 293_000).text).toBe("0:07");
  });

  it("rounds down a part second and never goes below zero", () => {
    expect(countdown(EXPIRES, MINTED + 500).seconds).toBe(299);
    expect(countdown(EXPIRES, MINTED + 300_000)).toEqual({
      seconds: 0,
      text: "0:00",
      expired: true,
    });
    expect(countdown(EXPIRES, MINTED + 400_000).expired).toBe(true);
  });

  it("a hub at its cap says in how many minutes it makes a code again; any other failure is none of it", () => {
    const refusal = (code: string, details: Record<string, unknown>) =>
      new HubRequestError(429, { code, message: "no", details });
    expect(pausedMinutes(refusal("invitations_paused", { retryAfterSeconds: 181 }))).toBe(4);
    expect(pausedMinutes(refusal("invitations_paused", { retryAfterSeconds: 5 }))).toBe(1);
    expect(pausedMinutes(refusal("invitations_paused", {}))).toBe(1);
    expect(pausedMinutes(refusal("rate_limited", { retryAfterSeconds: 181 }))).toBeNull();
    expect(pausedMinutes(new Error("away"))).toBeNull();
  });

  it("the code is read in two groups of three", () => {
    expect(spacedCode("483920")).toBe("483 920");
    expect(spacedCode("12")).toBe("12");
  });
});
