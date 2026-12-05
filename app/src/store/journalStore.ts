// The journal store: the one write path per object kind, every write validated against the
// contract schema before it is stored. Entries are append-only; there is no update or delete
// for an entry (tasks/CONVENTIONS.md). The store is a plain object over an idb database so
// tests can open it on fake-indexeddb with a fixed clock and device id.

import { monotonicFactory } from "ulid";
import type { IDBPObjectStore } from "idb";
import {
  counter,
  META_DEVICE_SEQ,
  META_LAST_PRINT_AT,
  openDatabase,
  type JournalDatabase,
  type JournalDb,
} from "./db.ts";
import {
  assertValid,
  validateEnvelope,
  validateIncident,
  validateJournalEntry,
  validateRegisterEntry,
} from "./schema.ts";
import { isLater, latestStatusChange, statusOf } from "./status.ts";
import {
  ENVELOPE_FORMAT,
  ENVELOPE_VERSION,
  type Clock,
  type Envelope,
  type Incident,
  type JournalEntry,
  type NewIncident,
  type NewJournalEntry,
  type NewRegisterEntry,
  type RegisterEntry,
  type Status,
} from "./types.ts";

export interface JournalStoreOptions {
  // IndexedDB database name. The app uses one; tests use a fresh name per test.
  name: string;
  // This device's id (settings); stamped on every entry as deviceId / createdOnDevice.
  deviceId: string;
  clock: Clock;
}

// Monotonic within one process: ids minted in the same millisecond still sort in creation
// order, so "time-ordered" holds for this device's own ids. Exported for the one id that is
// minted outside the store: a send-to-all's batchId (outgoing.ts, P1-01).
export const mintId = monotonicFactory();
const ulid = mintId;

// A caller may pass optional fields as `undefined`. The schema treats those as absent, but
// IndexedDB would keep the key and JSON would drop it, so strip them before validating: what
// is validated is exactly what is stored and exported.
function withoutUndefined<T extends object>(value: T): T {
  return Object.fromEntries(Object.entries(value).filter(([, v]) => v !== undefined)) as unknown as T;
}

// idb creates a transaction's `done` promise eagerly with no handler on it, so a transaction
// that is abandoned after an error must be aborted and its `done` awaited, or the rejection
// surfaces as unhandled.
async function abortQuietly(tx: { abort(): void; done: Promise<void> }): Promise<void> {
  try {
    tx.abort();
  } catch {
    // Already finished or aborting; nothing to do.
  }
  try {
    await tx.done;
  } catch {
    // Aborted on purpose.
  }
}

// Thrown by putIncident when the write would turn a real incident into a drill or a drill
// into a real incident (P1-05): the flag is fixed at creation, because every message of a
// drill went on the air with the ØVELSE prefix and a real incident's did not.
export class DrillChangeError extends Error {
  constructor(incidentId: string) {
    super(`incident ${incidentId} cannot change between drill and real`);
    this.name = "DrillChangeError";
  }
}

// Thrown by the register write paths when another entry already holds the public key. One
// radio is one register entry; a key is never shared (P0-03). The unique by-publicKey index
// is the second line of defence behind this check. A contact without a radio has no key and
// nothing to clash on (P3-06).
export class DuplicatePublicKeyError extends Error {
  readonly publicKey: string;
  readonly existingId: string;

  constructor(publicKey: string, existingId: string) {
    super(`register entry ${existingId} already has public key ${publicKey}`);
    this.name = "DuplicatePublicKeyError";
    this.publicKey = publicKey;
    this.existingId = existingId;
  }
}

type RegisterWriteStore = IDBPObjectStore<JournalDb, ("register" | "meta")[], "register", "readwrite">;

// Inside the write transaction, so a concurrent write cannot slip in between check and put.
// Only among the entries that have a key: a contact without a radio is not in the index.
async function assertPublicKeyFree(register: RegisterWriteStore, entry: RegisterEntry): Promise<void> {
  if (entry.publicKey === undefined) {
    return;
  }
  const holder = await register.index("by-publicKey").get(entry.publicKey);
  if (holder !== undefined && holder.id !== entry.id) {
    throw new DuplicatePublicKeyError(entry.publicKey, holder.id);
  }
}

export class JournalStore {
  readonly deviceId: string;
  readonly clock: Clock;
  private readonly db: JournalDatabase;

  constructor(db: JournalDatabase, options: JournalStoreOptions) {
    this.db = db;
    this.deviceId = options.deviceId;
    this.clock = options.clock;
  }

  close(): void {
    this.db.close();
  }

  // --- entries -------------------------------------------------------------------------

  // The single write path for journal entries, a radio message_out included (its text is the
  // caller's, as it goes on the air: outgoing.ts). Assigns id (ULID), deviceId, deviceSeq
  // (gap-free, from meta, in the same transaction as the write), timestamp and clockTrust;
  // validates; stores. A message_in whose dedupeKey is already stored is not stored again:
  // the existing entry is returned instead.
  async appendEntry(input: NewJournalEntry): Promise<JournalEntry> {
    const reading = this.clock();
    const tx = this.db.transaction(["entries", "meta"], "readwrite");
    try {
      const entries = tx.objectStore("entries");
      const meta = tx.objectStore("meta");

      if (input.type === "message_in" && input.dedupeKey !== undefined) {
        const existing = await entries.index("by-dedupeKey").get(input.dedupeKey);
        if (existing !== undefined) {
          await tx.done;
          return existing;
        }
      }

      const deviceSeq = counter(await meta.get(META_DEVICE_SEQ)) + 1;
      const entry = withoutUndefined({
        ...input,
        id: ulid(),
        deviceId: this.deviceId,
        deviceSeq,
        timestamp: reading.timestamp,
        clockTrust: reading.clockTrust,
      });
      assertValid(validateJournalEntry, entry, "journalEntry");

      await entries.add(entry);
      await meta.put(deviceSeq, META_DEVICE_SEQ);
      await tx.done;
      return entry;
    } catch (error) {
      await abortQuietly(tx);
      throw error;
    }
  }

  async getEntry(id: string): Promise<JournalEntry | undefined> {
    return await this.db.get("entries", id);
  }

  // All entries in id order (ULIDs, so time-ordered per device).
  async allEntries(): Promise<JournalEntry[]> {
    return await this.db.getAll("entries");
  }

  async entriesForIncident(incidentId: string): Promise<JournalEntry[]> {
    return await this.db.getAllFromIndex("entries", "by-incidentId", incidentId);
  }

  async entriesForCounterparty(counterpartyId: string): Promise<JournalEntry[]> {
    return await this.db.getAllFromIndex("entries", "by-counterpartyId", counterpartyId);
  }

  async entriesReferringTo(id: string): Promise<JournalEntry[]> {
    return await this.db.getAllFromIndex("entries", "by-refersTo", id);
  }

  async entryByDedupeKey(dedupeKey: string): Promise<JournalEntry | undefined> {
    return await this.db.getFromIndex("entries", "by-dedupeKey", dedupeKey);
  }

  // Derived status of a stored outgoing message: see status.ts. Null for a message by phone,
  // courier or verbal, which has no status chain (P3-07). An id that is not in the journal
  // has no status to derive and is refused.
  async statusOf(messageOutId: string): Promise<Status | null> {
    const message = await this.getEntry(messageOutId);
    if (message === undefined) {
      throw new RangeError(`entry ${messageOutId} is not in the journal`);
    }
    return statusOf(await this.entriesReferringTo(messageOutId), message);
  }

  // When this register entry was last heard from: the timestamp of the latest message_in
  // whose counterparty it is (P0-06), or null when none. Derived on every call; nothing is
  // stored on the register entry.
  async lastHeardAt(counterpartyId: string): Promise<string | null> {
    let latest: JournalEntry | undefined;
    for (const entry of await this.entriesForCounterparty(counterpartyId)) {
      if (entry.type !== "message_in") {
        continue;
      }
      if (latest === undefined || isLater(entry, latest)) {
        latest = entry;
      }
    }
    return latest?.timestamp ?? null;
  }

  // --- counters (meta) -----------------------------------------------------------------

  async lastDeviceSeq(): Promise<number> {
    return counter(await this.db.get("meta", META_DEVICE_SEQ));
  }

  // --- print (meta, P1-04) --------------------------------------------------------------

  // When the journal was last printed (ISO timestamp), or null when never. Moved only by
  // recordPrint, after a print.
  async lastPrintAt(): Promise<string | null> {
    const value = await this.db.get("meta", META_LAST_PRINT_AT);
    return typeof value === "string" ? value : null;
  }

  async recordPrint(printedAt: string): Promise<void> {
    await this.db.put("meta", printedAt, META_LAST_PRINT_AT);
  }

  // --- incidents -----------------------------------------------------------------------

  // An edit of an incident: stamped with this write's time (`updatedAt`, P4-01 — a peer keeps
  // the newest version), then written.
  async putIncident(incident: Incident): Promise<Incident> {
    return await this.writeIncident({ ...incident, updatedAt: this.clock().timestamp });
  }

  // The single write path for incidents: validate, then put (insert or replace by id). The
  // drill flag of a stored incident never changes (P1-05): a put that would flip it is
  // refused inside the transaction, so a concurrent create cannot slip past the check.
  private async writeIncident(incident: Incident): Promise<Incident> {
    const value = withoutUndefined(incident);
    assertValid(validateIncident, value, "incident");
    const tx = this.db.transaction("incidents", "readwrite");
    try {
      const existing = await tx.store.get(value.id);
      if (existing !== undefined && (existing.drill === true) !== (value.drill === true)) {
        throw new DrillChangeError(value.id);
      }
      await tx.store.put(value);
      await tx.done;
      return value;
    } catch (error) {
      await abortQuietly(tx);
      throw error;
    }
  }

  // A drill is stored with `drill: true`; a real incident has no `drill` key at all (the
  // schema's "absent means real"), so real incidents look the same before and after P1-05.
  async createIncident(input: NewIncident): Promise<Incident> {
    const reading = this.clock();
    return await this.writeIncident({
      ...input,
      drill: input.drill === true ? true : undefined,
      id: ulid(),
      createdAt: reading.timestamp,
      clockTrust: reading.clockTrust,
      createdOnDevice: this.deviceId,
      updatedAt: reading.timestamp,
    });
  }

  async getIncident(id: string): Promise<Incident | undefined> {
    return await this.db.get("incidents", id);
  }

  async allIncidents(): Promise<Incident[]> {
    return await this.db.getAll("incidents");
  }

  // An incident is open when it exists and its latest status_change (text-protocol.md: the
  // latest one wins) is not `closed`; an incident with no status_change yet is open.
  async isIncidentOpen(incidentId: string): Promise<boolean> {
    const incident = await this.getIncident(incidentId);
    if (incident === undefined) {
      return false;
    }
    const latest = latestStatusChange(await this.entriesReferringTo(incidentId), incidentId);
    return latest === undefined || latest.newStatus !== "closed";
  }

  // --- register ------------------------------------------------------------------------

  // An edit of a register entry: stamped with this write's time (`updatedAt`, P4-01), then
  // written.
  async putRegisterEntry(entry: RegisterEntry): Promise<RegisterEntry> {
    return await this.writeRegisterEntry({ ...entry, updatedAt: this.clock().timestamp });
  }

  // The single write path for register entries: validate (the schema refuses a key without
  // an origin and an origin without a key, P3-06), check that no other entry holds the
  // public key, then put (insert or replace by id). Register entries are mutable; the
  // journal note about an edit is the caller's business (register.ts).
  private async writeRegisterEntry(entry: RegisterEntry): Promise<RegisterEntry> {
    const value = withoutUndefined(entry);
    assertValid(validateRegisterEntry, value, "registerEntry");
    const tx = this.db.transaction(["register"], "readwrite");
    try {
      const register = tx.objectStore("register");
      await assertPublicKeyFree(register, value);
      await register.put(value);
      await tx.done;
      return value;
    } catch (error) {
      await abortQuietly(tx);
      throw error;
    }
  }

  async createRegisterEntry(input: NewRegisterEntry): Promise<RegisterEntry> {
    const reading = this.clock();
    return await this.writeRegisterEntry({
      ...input,
      id: ulid(),
      createdAt: reading.timestamp,
      createdOnDevice: this.deviceId,
      updatedAt: reading.timestamp,
    });
  }

  // Several new entries in one transaction, all or nothing: the ad hoc batch ("radio #1" …
  // "radio #N") and the CSV import (P1-06; since P3-06 a row without a key is a contact
  // without a radio, stored like any other). A key that is invalid, already in the register
  // or repeated within the batch leaves the store untouched. Returns the entries in input
  // order.
  async createRegisterEntries(inputs: readonly NewRegisterEntry[]): Promise<RegisterEntry[]> {
    const values: RegisterEntry[] = [];
    for (const input of inputs) {
      const reading = this.clock();
      const value = withoutUndefined({
        ...input,
        id: ulid(),
        createdAt: reading.timestamp,
        createdOnDevice: this.deviceId,
        updatedAt: reading.timestamp,
      });
      assertValid(validateRegisterEntry, value, "registerEntry");
      values.push(value);
    }

    const tx = this.db.transaction(["register"], "readwrite");
    try {
      const register = tx.objectStore("register");
      for (const value of values) {
        // Earlier adds in this transaction are visible here, so a key repeated within the
        // batch is caught by the same check as one already in the store.
        await assertPublicKeyFree(register, value);
        await register.add(value);
      }
      await tx.done;
      return values;
    } catch (error) {
      await abortQuietly(tx);
      throw error;
    }
  }

  async registerEntryByPublicKey(publicKey: string): Promise<RegisterEntry | undefined> {
    return await this.db.getFromIndex("register", "by-publicKey", publicKey);
  }

  async getRegisterEntry(id: string): Promise<RegisterEntry | undefined> {
    return await this.db.get("register", id);
  }

  async allRegisterEntries(): Promise<RegisterEntry[]> {
    return await this.db.getAll("register");
  }

  // --- envelope ------------------------------------------------------------------------

  // The export file's content: the schema's envelope around everything in the store, read
  // in one transaction, validated before it is handed out. With `scope`, only the incidents
  // of that kind (drills, or real ones) and their entries (P1-05: drill journals are kept
  // apart in exports); the register is shared and always complete. Without it, everything.
  async exportEnvelope(scope?: { drill: boolean }): Promise<Envelope> {
    const tx = this.db.transaction(["incidents", "register", "entries"], "readonly");
    let incidents = await tx.objectStore("incidents").getAll();
    const register = await tx.objectStore("register").getAll();
    let entries = await tx.objectStore("entries").getAll();
    await tx.done;

    if (scope !== undefined) {
      incidents = incidents.filter((incident) => (incident.drill === true) === scope.drill);
      const kept = new Set(incidents.map((incident) => incident.id));
      entries = entries.filter((entry) => kept.has(entry.incidentId));
    }

    const envelope: Envelope = {
      format: ENVELOPE_FORMAT,
      version: ENVELOPE_VERSION,
      deviceId: this.deviceId,
      exportedAt: this.clock().timestamp,
      incidents,
      register,
      entries,
    };
    assertValid(validateEnvelope, envelope, "envelope");
    return envelope;
  }

  // Loads an envelope as it is: ids, deviceSeq and timestamps are kept, nothing is assigned.
  // Used only by tests for now (round-trip of contract/examples/walkthrough.json); a later
  // phase may build restore/merge on it. All or nothing: the envelope is validated first and
  // written in one transaction, so a duplicate id or dedupeKey leaves the store untouched.
  // The device's own counter catches up with the highest deviceSeq among its entries.
  async importEnvelope(envelope: Envelope): Promise<void> {
    assertValid(validateEnvelope, envelope, "envelope");
    const tx = this.db.transaction(["incidents", "register", "entries", "meta"], "readwrite");
    try {
      for (const incident of envelope.incidents) {
        await tx.objectStore("incidents").put(incident);
      }
      for (const entry of envelope.register) {
        await tx.objectStore("register").put(entry);
      }
      for (const entry of envelope.entries) {
        await tx.objectStore("entries").add(entry);
      }

      const meta = tx.objectStore("meta");
      let deviceSeq = counter(await meta.get(META_DEVICE_SEQ));
      for (const entry of envelope.entries) {
        if (entry.deviceId === this.deviceId) {
          deviceSeq = Math.max(deviceSeq, entry.deviceSeq);
        }
      }
      await meta.put(deviceSeq, META_DEVICE_SEQ);

      await tx.done;
    } catch (error) {
      await abortQuietly(tx);
      throw error;
    }
  }
}

export async function openJournalStore(options: JournalStoreOptions): Promise<JournalStore> {
  const db = await openDatabase(options.name);
  return new JournalStore(db, options);
}
