// Where a radio message is on its way out (P3-08): transmitting, waiting, or held by nobody,
// read off the hub's queue state (P4-06).

import { describe, expect, it } from "vitest";
import type { ActiveSend, QueueState } from "../sync/radioTypes.ts";
import { inflightText, sendStateOf } from "./sendState.ts";

const A = "01JB8ZK3QX9V2M4N6P8R0T2W4A";
const B = "01JB8ZK3QX9V2M4N6P8R0T2W4B";

function active(messageId: string, phase: ActiveSend["phase"]): ActiveSend {
  return { messageId, attempt: 0, maxAttempts: 3, phase, deadlineAt: null };
}

const NOBODY: QueueState = {
  phase: "idle",
  waiting: [],
  sending: null,
  active: null,
  nextTransmissionAt: null,
  gapSeconds: 10,
  batches: [],
  errors: {},
};

describe("sendStateOf", () => {
  it("is null when the queue holds nothing of the message, and when there is no hub to ask", () => {
    expect(sendStateOf(A, NOBODY)).toBeNull();
    expect(
      sendStateOf(A, { ...NOBODY, active: active(B, "awaiting_ack"), waiting: [B] }),
    ).toBeNull();
    expect(sendStateOf(A, null)).toBeNull();
  });

  it("is transmitting while the active send is sending or awaiting the ack", () => {
    expect(sendStateOf(A, { ...NOBODY, active: active(A, "sending") })).toBe("transmitting");
    expect(sendStateOf(A, { ...NOBODY, active: active(A, "awaiting_ack") })).toBe("transmitting");
  });

  it("is waiting while preparing, handed to the outbox, or waiting its turn — paused or not", () => {
    expect(sendStateOf(A, { ...NOBODY, active: active(A, "preparing") })).toBe("waiting");
    expect(sendStateOf(A, { ...NOBODY, sending: A })).toBe("waiting");
    const paused: QueueState = { ...NOBODY, phase: "paused", waiting: [B, A] };
    expect(sendStateOf(A, paused)).toBe("waiting");
  });

  it("a live transmission wins over every other hold", () => {
    expect(
      sendStateOf(A, { ...NOBODY, active: active(A, "awaiting_ack"), waiting: [A], sending: A }),
    ).toBe("transmitting");
  });
});

describe("inflightText", () => {
  it("names the outbox's phase with the attempt from 1, or the wait, or nothing", () => {
    expect(
      inflightText(A, { ...NOBODY, active: { ...active(A, "awaiting_ack"), attempt: 1 } }),
    ).toEqual({
      key: "send.inflight.awaiting_ack",
      params: { attempt: 2, max: 3 },
    });
    expect(inflightText(A, { ...NOBODY, waiting: [A] })).toEqual({ key: "send.inflight.queued" });
    expect(inflightText(A, { ...NOBODY, sending: A })).toEqual({ key: "send.inflight.queued" });
    expect(inflightText(A, NOBODY)).toBeNull();
    expect(inflightText(A, null)).toBeNull();
  });
});
