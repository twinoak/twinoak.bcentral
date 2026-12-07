// When a waiting message can go out at the earliest (P0-08; a rule of its own since P5-03): the
// hub's own estimate for the message when its queue carries one (`earliestAt`), else counted here
// from the next transmission and the gaps in front of it. Null once the message is not waiting.

import type { QueueState } from "../sync/radioTypes.ts";

export function earliestMs(queue: QueueState, messageId: string, nowMs: number): number | null {
  const index = queue.waiting.indexOf(messageId);
  if (index === -1) {
    return null;
  }
  const estimate = Date.parse(queue.earliestAt?.[messageId] ?? "");
  if (!Number.isNaN(estimate)) {
    return Math.max(0, estimate - nowMs);
  }
  const next = queue.nextTransmissionAt === null ? 0 : Date.parse(queue.nextTransmissionAt) - nowMs;
  return Math.max(0, next) + index * queue.gapSeconds * 1000;
}

// The time to drain, counting the gaps alone. `gapSeconds` is a number, not a whole one (P5-02).
export function drainMs(queue: QueueState): number {
  return queue.waiting.length * queue.gapSeconds * 1000;
}
