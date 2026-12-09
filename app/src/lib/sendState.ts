// Where a radio message is on its way out (P3-08; since P4-06 read off the hub's queue state,
// contract/sync-api.openapi.yaml QueueState), as one pure rule. Two facts, never one:
//
//   transmitting  the hub's active send for the message has handed the radio the payload and
//                 awaits the ack (phases sending and awaiting_ack): the attempt is on the air
//                 and cannot be taken back. Give up and Retry are hidden; nothing else is.
//   waiting       the message is on its way but nothing is on the air: waiting in the hub's
//                 queue (also while the queue is paused for lack of a radio), handed to the
//                 outbox but not yet transmitting (preparing). It can be given up by hand,
//                 which takes it out of the queue; there is nothing to retry.
//   null          nobody holds it — or no hub is reachable, in which case nothing can be said.
//
// The status column shows the same words for both (the outbox's phase, or "waiting for its
// turn"); inflightKey() names the key.

import type { ActiveSend, QueueState, SendPhase } from "../sync/radioTypes.ts";
import { checked, type Params } from "../i18n/numberPlaceholders.ts";

export type SendState = "transmitting" | "waiting" | null;

export const TRANSMITTING_PHASES: readonly SendPhase[] = ["sending", "awaiting_ack"];

export type QueueLike = Pick<QueueState, "waiting" | "sending" | "active">;

export function isTransmitting(active: ActiveSend | null, messageId: string): boolean {
  return (
    active !== null && active.messageId === messageId && TRANSMITTING_PHASES.includes(active.phase)
  );
}

export function sendStateOf(messageId: string, queue: QueueLike | null): SendState {
  if (queue === null) {
    return null;
  }
  if (isTransmitting(queue.active, messageId)) {
    return "transmitting";
  }
  if (
    queue.active?.messageId === messageId ||
    queue.sending === messageId ||
    queue.waiting.includes(messageId)
  ) {
    return "waiting";
  }
  return null;
}

// The status column's words while the hub holds the message: the outbox's phase with the
// attempt, or "waiting for its turn"; null when nobody holds it.
export interface InflightText {
  key: string;
  params?: Params;
}

export function inflightText(messageId: string, queue: QueueLike | null): InflightText | null {
  if (queue === null) {
    return null;
  }
  const active = queue.active;
  if (active !== null && active.messageId === messageId) {
    return {
      key: `send.inflight.${active.phase}`,
      params: checked({ attempt: active.attempt + 1, max: active.maxAttempts }),
    };
  }
  if (queue.sending === messageId || queue.waiting.includes(messageId)) {
    return { key: "send.inflight.queued" };
  }
  return null;
}
