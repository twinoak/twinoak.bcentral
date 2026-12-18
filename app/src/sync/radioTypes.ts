// The hub's radio shapes (contract/sync-api.openapi.yaml, radio), written by hand from the
// contract like store/types.ts: what `GET /radio/state` and the `radio` event carry, what the
// queue page and the status column read since the radio moved to the hub (P4-06).

export type RadioConnection = "disconnected" | "connecting" | "connected" | "blind";

// Why the hub's radio is disconnected (RadioState.reason); null while connected or never
// connected.
export type DisconnectReason = "unplugged" | "lost" | "silent" | "gaveUp";

export interface SelfInfo {
  publicKey: string;
  name: string;
  txPower?: number;
  maxTxPower?: number;
  radioFreqKhz?: number;
  radioBwHz?: number;
  radioSf?: number;
  radioCr?: number;
  firmwareVersion?: string;
  manufacturerModel?: string;
  maxContacts?: number;
}

export interface CompanionContact {
  publicKey: string;
  name: string;
  type: number;
  flags: number;
  outPathLen: number;
  lastAdvertAt: string | null;
  lastModifiedAt: string | null;
  // The register entry bound to this key, when there is one.
  registerEntryId: string | null;
}

export interface ContactsLoaded {
  known: number;
  registered: number;
  max: number;
}

export type SendPhase = "preparing" | "sending" | "awaiting_ack";

export interface ActiveSend {
  messageId: string;
  // 0 for the first transmission, as on the wire.
  attempt: number;
  maxAttempts: number;
  phase: SendPhase;
  deadlineAt: string | null;
}

export interface QueueBatch {
  id: string;
  createdAt: string;
  restored: boolean;
  messageIds: string[];
}

export type QueuePhase = "idle" | "paused" | "gap" | "sending";

export interface QueueState {
  phase: QueuePhase;
  waiting: string[];
  sending: string | null;
  active: ActiveSend | null;
  nextTransmissionAt: string | null;
  gapSeconds: number;
  batches: QueueBatch[];
  errors: Record<string, string>;
  // Message id -> the hub's own estimate of when it goes out at the earliest. Not in the
  // contract yet: the queue page uses it when a hub serves it (lib/queueEstimate.ts).
  earliestAt?: Record<string, string>;
}

// The hub's latest reading of the companion's clock (P4-15): companion minus hub in ms, the
// companion's second at its middle; gnssFix is null while the firmware reports none (P5-02), and
// gnssFixReason says why it is what it is (P5-17).
export type GnssFixReason = "fix" | "searching" | "receiver_off" | "no_receiver" | "not_reported";

export interface CompanionClock {
  epochSeconds: number;
  sampledAt: string;
  offsetMs: number;
  gnssFix: boolean | null;
  gnssFixReason: GnssFixReason;
}

export interface RadioState {
  connected: boolean;
  state: RadioConnection;
  reason: DisconnectReason | null;
  lastHeardAt: string | null;
  blindAfterSeconds: number;
  selfInfo: SelfInfo | null;
  clockDriftSeconds: number | null;
  companionClock: CompanionClock | null;
  contacts: ContactsLoaded | null;
  queue: QueueState;
  // Messages the radio heard that the hub holds because the store refused their write (P5-30).
  heldMessages: number;
  at: string;
}

// The companion's contact types (MeshCore ADV_TYPE_*), for the radio page's table.
export const ADV_TYPE_NONE = 0;
export const ADV_TYPE_SENSOR = 4;
