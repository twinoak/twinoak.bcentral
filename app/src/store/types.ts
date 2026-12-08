// TypeScript shapes of the objects in contract/journal.schema.json, written by hand from the
// schema. The schema is the law: every write is validated against it (schema.ts); these types
// only make the code readable. Field names are the contract's words.

export type ClockTrust = "ntp" | "manual" | "unknown";

// What the store stamps on everything it creates: the time it was taken and how far the
// device's clock could be trusted at that moment (src/lib/clock.svelte.ts in the app).
export interface ClockReading {
  timestamp: string;
  clockTrust: ClockTrust;
}

export type Clock = () => ClockReading;

export type Transport = "mesh" | "phone" | "courier" | "verbal";

export type EntryType =
  | "message_out"
  | "message_in"
  | "note"
  | "status_change"
  | "correction"
  // Something to follow up on, opened from any entry (P3-05); refersTo is the origin entry,
  // text the title. Open until a status_change closed refers to it, reopened by reopened.
  | "point"
  // A register entry assigned to a point, or released from it (P4-14): refersTo is the point,
  // counterpartyId the register entry, `assigned` true or false. Append-only like everything
  // else; the current assignments are the latest entry per pair (store/assignments.ts).
  | "assignment";

// A radio message is pending → sent → delivered, or given_up (text-protocol.md v2); closed and
// reopened are the incident's and a point's. Text protocol v1's roger — the `R` / `Rn` parsing,
// the human-confirmation status, the `#n ` numbering on the air and the staff's "close" of an
// unconfirmed message — was removed 2026-12-05 (P4-00, docs/decisions.md): nothing in a message
// is parsed, and delivered is the end of the chain.
export type Status = "pending" | "sent" | "delivered" | "given_up" | "closed" | "reopened";

export type RegisterOrigin = "issued" | "adhoc" | "private";

// An incident and a register entry are the two mutable shapes: the store stamps `updatedAt`
// on every write (P4-01, contract/sync-protocol.md), and a peer holding two versions keeps
// the newest.
export interface Incident {
  id: string;
  name: string;
  createdAt: string;
  clockTrust: ClockTrust;
  createdOnDevice: string;
  updatedAt: string;
  createdBy: string;
  drill?: boolean;
}

// A contact: a person the staff talk to (P3-06). Some have a radio — publicKey set, and with
// it origin, which the schema requires exactly then — and some are reached by phone, courier
// or in person and have neither.
export interface RegisterEntry {
  id: string;
  publicKey?: string;
  label: string;
  person?: string;
  phone?: string;
  street?: string;
  role?: string;
  origin?: RegisterOrigin;
  notes?: string;
  createdAt: string;
  createdOnDevice: string;
  updatedAt: string;
}

// A contact with a radio: what the MeshCore tab, the send-to-all form, the status request and
// the outbox take. `hasRadio` (register.ts) narrows to it.
export type RadioContact = RegisterEntry & { publicKey: string; origin: RegisterOrigin };

export interface JournalEntry {
  id: string;
  incidentId: string;
  deviceId: string;
  deviceSeq: number;
  timestamp: string;
  clockTrust: ClockTrust;
  operator: string;
  type: EntryType;
  transport?: Transport;
  counterpartyId?: string;
  // Set on every message_out one send-to-all created (P1-01); absent on a single send.
  batchId?: string;
  // The points this entry is tagged with (P4-14), set at creation and never changed: on a
  // message_out the point the operator was in, on a message_in the sender's assignments at
  // arrival, on a note what the operator chose. Absent = untagged, which is normal.
  pointIds?: string[];
  // assignment only: true = assigned to the point from this entry on, false = released.
  assigned?: boolean;
  text?: string;
  refersTo?: string;
  newStatus?: Status;
  dedupeKey?: string;
  // ECDSA P-256 by the creating device's enrolment key over the entry's RFC 8785 canonical form
  // without this field (P4-16, lib/entrySignature.ts): the store stamps it on every write this
  // device makes; the hub verifies it on ingest and the export carries it.
  signature?: string;
}

// What a caller hands to appendEntry: everything the store does not assign itself.
export type NewJournalEntry = Omit<
  JournalEntry,
  "id" | "deviceId" | "deviceSeq" | "timestamp" | "clockTrust" | "signature"
>;

export type NewIncident = Omit<
  Incident,
  "id" | "createdAt" | "clockTrust" | "createdOnDevice" | "updatedAt"
>;

export type NewRegisterEntry = Omit<
  RegisterEntry,
  "id" | "createdAt" | "createdOnDevice" | "updatedAt"
>;

// An ECDSA P-256 public key as a JWK: a device's enrolment key as the hub publishes it
// (contract: $defs/devicePublicKey).
export interface DevicePublicKey {
  kty: "EC";
  crv: "P-256";
  x: string;
  y: string;
}

// A key a re-enrolment replaced (P5-10, contract: $defs/previousKey): the key and the moment
// until which a hub still takes a new entry signed with it (the rotation plus seven days). A
// reader of an export verifies against it for ever.
export interface PreviousDevicePublicKey extends DevicePublicKey {
  validUntil: string;
}

// A device as an export carries it (P4-16, contract: $defs/device): what a reader needs to verify
// the entries that name it — its current key and the keys earlier enrolments used, its name and
// role for the report, whether it was revoked. The store keeps the hub's device list in this
// shape (synced by the sync client) and writes it into the export.
export interface ExportDevice {
  deviceId: string;
  name: string;
  role: "staff" | "admin" | "hub";
  publicKey: DevicePublicKey;
  previousKeys?: PreviousDevicePublicKey[];
  revoked?: boolean;
}

// The export file and the sync batch. `devices` is the export's (the keys to verify it with);
// a sync push never carries it.
export interface Envelope {
  format: "bcentral-journal";
  version: 1;
  deviceId: string;
  exportedAt: string;
  incidents: Incident[];
  register: RegisterEntry[];
  entries: JournalEntry[];
  devices?: ExportDevice[];
}

export const ENVELOPE_FORMAT = "bcentral-journal";
export const ENVELOPE_VERSION = 1;
