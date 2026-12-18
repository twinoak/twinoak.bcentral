// The journal store: the one write path per object kind, every write validated against the
// contract schema before it is stored. Entries are append-only; there is no update or delete
// for an entry (tasks/CONVENTIONS.md). The store is a plain object over an idb database so
// tests can open it on fake-indexeddb with a fixed clock and device id.

import { monotonicFactory } from "ulid";
import type { IDBPObjectStore } from "idb";
import { canonicalJson, newerWins } from "../lib/canonical.ts";
import { entrySigningMessage } from "../lib/entrySignature.ts";
import {
  counter,
  META_DEVICE_SEQ,
  META_DEVICES,
  META_INCIDENTS_WRITTEN_HERE,
  META_LAST_PRINT_AT,
  META_REGISTER_WRITTEN_HERE,
  openDatabase,
  type DatabaseHooks,
  type JournalDatabase,
  type JournalDb,
  type MetaValue,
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
  type ExportDevice,
  type Incident,
  type JournalEntry,
  type NewIncident,
  type NewJournalEntry,
  type NewRegisterEntry,
  type RegisterEntry,
  type Status,
} from "./types.ts";

// The signer of this device's entries (P4-16): the signature over the entry's canonical form,
// or null while this browser has no key yet (nothing is recorded before enrolment, but a store
// opened without one still works, as the tests' do).
export type EntrySigner = (message: string) => Promise<string | null>;

export interface JournalStoreOptions {
  // IndexedDB database name. The app uses one; tests use a fresh name per test.
  name: string;
  // This device's id, stamped on every entry as deviceId / createdOnDevice. A string, or a
  // function read at every write: in the app the id is the one the hub minted at enrolment
  // (settings, P4-06), which the store is opened before.
  deviceId: string | (() => string);
  clock: Clock;
  // Signs every entry appendEntry stores with the device key (lib/entrySignature.ts); absent,
  // entries are stored unsigned (a hub that requires signatures refuses them).
  sign?: EntrySigner;
  // What the database says about other tabs (P5-16, db.ts): an upgrade held back, a newer tab.
  hooks?: DatabaseHooks;
}

// A stamp a hub answered a push with (P5-16, the contract's StampedObject): the `updatedAt`
// the hub holds one incident or register entry under.
export interface HubStamp {
  id: string;
  kind: "incident" | "register";
  updatedAt: string;
}

// What changed in the store, for the listeners (P4-06): the sync client pushes after a local
// write and the screens reload after a remote one. `remote` is true for an object that came
// from a hub (merge*), false for one written here.
export interface StoreChange {
  kind: "entry" | "incident" | "register";
  remote: boolean;
  // A local write's objects as stored (P5-29): the sync client adds them to the push it keeps
  // ready for a page that is being hidden, in this turn, without reading the database.
  written?: readonly (JournalEntry | Incident | RegisterEntry)[];
}

export type StoreListener = (change: StoreChange) => void;

// The outcome of a merge (P4-06, contract/sync-protocol.md "Idempotency"): stored, or already
// held — the same id (or dedupe key), or a version no newer than the one held.
export type MergeOutcome = "accepted" | "known";

// Monotonic within one process: ids minted in the same millisecond still sort in creation
// order, so "time-ordered" holds for this device's own ids. Exported for the one id that is
// minted outside the store: a send-to-all's batchId (outgoing.ts, P1-01).
export const mintId = monotonicFactory();
const ulid = mintId;

// A caller may pass optional fields as `undefined`. The schema treats those as absent, but
// IndexedDB would keep the key and JSON would drop it, so strip them before validating: what
// is validated is exactly what is stored and exported.
function withoutUndefined<T extends object>(value: T): T {
  return Object.fromEntries(
    Object.entries(value).filter(([, v]) => v !== undefined),
  ) as unknown as T;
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

type RegisterWriteStore = IDBPObjectStore<
  JournalDb,
  ("register" | "meta")[],
  "register",
  "readwrite"
>;

// The `meta` store inside a transaction, whichever other stores the transaction spans.
interface MetaReadStore {
  get(key: string): Promise<MetaValue | undefined>;
}

interface MetaWriteStore extends MetaReadStore {
  put(value: MetaValue, key: string): Promise<unknown>;
}

// What this device last wrote of one incident or register entry (P5-01, P5-16; db.ts
// META_REGISTER_WRITTEN_HERE): the content, and whether a hub has answered a push of it. While
// `pushed` is false the row is an edit no hub has taken yet.
interface OwnEdit {
  content: string;
  pushed: boolean;
}

type OwnEditsKey = typeof META_REGISTER_WRITTEN_HERE | typeof META_INCIDENTS_WRITTEN_HERE;

// What a row says, whatever its stamp: the canonical form without `updatedAt` — the hub's
// "reads the same" (contract/sync-protocol.md, "Idempotency").
function contentOf(row: Incident | RegisterEntry): string {
  const copy: Record<string, unknown> = { ...row };
  delete copy["updatedAt"];
  return canonicalJson(copy);
}

// Read and written inside the row's own transaction, so the two never disagree.
async function readOwnEdits(meta: MetaReadStore, key: OwnEditsKey): Promise<Map<string, OwnEdit>> {
  const edits = new Map<string, OwnEdit>();
  const stored = await meta.get(key);
  if (typeof stored !== "string") {
    return edits;
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(stored);
  } catch {
    return edits;
  }
  if (typeof parsed !== "object" || parsed === null || Array.isArray(parsed)) {
    return edits;
  }
  for (const [id, value] of Object.entries(parsed as Record<string, unknown>)) {
    const edit = value as Partial<OwnEdit> | null;
    if (edit !== null && typeof edit.content === "string" && typeof edit.pushed === "boolean") {
      edits.set(id, { content: edit.content, pushed: edit.pushed });
    }
  }
  return edits;
}

async function saveOwnEdits(
  meta: MetaWriteStore,
  key: OwnEditsKey,
  edits: ReadonlyMap<string, OwnEdit>,
): Promise<void> {
  const sorted = [...edits.entries()].sort(([a], [b]) => (a < b ? -1 : 1));
  await meta.put(JSON.stringify(Object.fromEntries(sorted)), key);
}

// Whether the local row is an edit of this device that no hub has taken yet (P5-16): it wins
// over anything pulled or heard on the stream, whatever the stamps.
function isUnpushed(edits: ReadonlyMap<string, OwnEdit>, id: string): boolean {
  return edits.get(id)?.pushed === false;
}

// A hub's version is about to replace the local row: whether it replaces what this device last
// wrote and reads differently (the operator is told). The note of that edit goes with it; the
// device's own edit coming back under a hub's stamp is no news and keeps its note.
function loseOwnEdit(edits: Map<string, OwnEdit>, incoming: Incident | RegisterEntry): boolean {
  const own = edits.get(incoming.id);
  if (own === undefined || own.content === contentOf(incoming)) {
    return false;
  }
  edits.delete(incoming.id);
  return true;
}

// Inside the write transaction, so a concurrent write cannot slip in between check and put.
// Only among the entries that have a key: a contact without a radio is not in the index.
async function assertPublicKeyFree(
  register: RegisterWriteStore,
  entry: RegisterEntry,
): Promise<void> {
  if (entry.publicKey === undefined) {
    return;
  }
  const holder = await register.index("by-publicKey").get(entry.publicKey);
  if (holder !== undefined && holder.id !== entry.id) {
    throw new DuplicatePublicKeyError(entry.publicKey, holder.id);
  }
}

export class JournalStore {
  readonly clock: Clock;
  private readonly db: JournalDatabase;
  private readonly readDeviceId: () => string;
  private readonly sign: EntrySigner | null;
  private readonly listeners = new Set<StoreListener>();

  constructor(db: JournalDatabase, options: JournalStoreOptions) {
    this.db = db;
    const id = options.deviceId;
    this.readDeviceId = typeof id === "string" ? () => id : id;
    this.clock = options.clock;
    this.sign = options.sign ?? null;
  }

  // This device's id as it is now (empty until the hub has enrolled the browser, P4-06).
  get deviceId(): string {
    return this.readDeviceId();
  }

  close(): void {
    this.db.close();
  }

  // Called after every write, local or merged. A listener that throws stops nothing. Returns
  // the unsubscribe.
  onChange(listener: StoreListener): () => void {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  }

  private changed(
    kind: StoreChange["kind"],
    remote: boolean,
    written?: StoreChange["written"],
  ): void {
    for (const listener of [...this.listeners]) {
      try {
        listener(written === undefined ? { kind, remote } : { kind, remote, written });
      } catch {
        // A listener's failure is its own; the write is done.
      }
    }
  }

  // --- meta (generic, P4-06) -------------------------------------------------------------

  async getMeta(key: string): Promise<MetaValue | undefined> {
    return await this.db.get("meta", key);
  }

  async putMeta(key: string, value: MetaValue): Promise<void> {
    await this.db.put("meta", value, key);
  }

  async deleteMeta(key: string): Promise<void> {
    await this.db.delete("meta", key);
  }

  // --- entries -------------------------------------------------------------------------

  // The single write path for journal entries, a radio message_out included (its text is the
  // caller's, as it goes on the air: outgoing.ts). Assigns id (ULID), deviceId, deviceSeq
  // (gap-free, from meta), timestamp and clockTrust; signs with the device key (P4-16);
  // validates; stores. A message_in whose dedupeKey is already stored is not stored again:
  // the existing entry is returned instead.
  //
  // The signature is made over the whole entry, deviceSeq included, and WebCrypto's promise
  // cannot be awaited inside an IndexedDB transaction (the transaction commits when no request
  // of its own is pending). So the next number is read, the entry is built and signed, and the
  // write transaction then checks that the counter is still where it was read — if another
  // write slipped in between, the entry is built again on the new number. Writes from one page
  // are serial in practice; the check keeps the run gap-free if they are not.
  async appendEntry(input: NewJournalEntry): Promise<JournalEntry> {
    const reading = this.clock();
    for (;;) {
      const held = await this.lastDeviceSeq();
      const deviceSeq = held + 1;
      const entry: JournalEntry = withoutUndefined({
        ...input,
        id: ulid(),
        deviceId: this.deviceId,
        deviceSeq,
        timestamp: reading.timestamp,
        clockTrust: reading.clockTrust,
      });
      if (this.sign !== null) {
        const signature = await this.sign(entrySigningMessage(entry));
        if (signature !== null) {
          entry.signature = signature;
        }
      }
      assertValid(validateJournalEntry, entry, "journalEntry");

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
        if (counter(await meta.get(META_DEVICE_SEQ)) !== held) {
          // Another write took this number while the signature was made: once more.
          await abortQuietly(tx);
          continue;
        }
        await entries.add(entry);
        await meta.put(deviceSeq, META_DEVICE_SEQ);
        await tx.done;
      } catch (error) {
        await abortQuietly(tx);
        throw error;
      }
      this.changed("entry", false, [entry]);
      return entry;
    }
  }

  // An entry from a hub (P4-06: a pull, a push's answer, an SSE event), stored as it is after
  // validation — union: an id already held is known, and so is a mesh message_in whose dedupe
  // key is held under another id (the companion's retry and a replay look the same). This
  // device's own counter catches up with an entry of its own (a store that was wiped and
  // re-enrolled, the sync client's replays), so the next local write gets the next number.
  async mergeEntry(entry: JournalEntry): Promise<MergeOutcome> {
    const value = withoutUndefined(entry);
    assertValid(validateJournalEntry, value, "journalEntry");
    const tx = this.db.transaction(["entries", "meta"], "readwrite");
    try {
      const entries = tx.objectStore("entries");
      if ((await entries.get(value.id)) !== undefined) {
        await tx.done;
        return "known";
      }
      if (
        value.dedupeKey !== undefined &&
        (await entries.index("by-dedupeKey").get(value.dedupeKey)) !== undefined
      ) {
        await tx.done;
        return "known";
      }
      await entries.add(value);
      if (value.deviceId === this.deviceId) {
        const meta = tx.objectStore("meta");
        const held = counter(await meta.get(META_DEVICE_SEQ));
        if (value.deviceSeq > held) {
          await meta.put(value.deviceSeq, META_DEVICE_SEQ);
        }
      }
      await tx.done;
    } catch (error) {
      await abortQuietly(tx);
      throw error;
    }
    this.changed("entry", true);
    return "accepted";
  }

  async getEntry(id: string): Promise<JournalEntry | undefined> {
    return await this.db.get("entries", id);
  }

  // All entries in id order (ULIDs, so time-ordered per device).
  async allEntries(): Promise<JournalEntry[]> {
    return await this.db.getAll("entries");
  }

  // One device's entries with deviceSeq above `seq`, in deviceSeq order: what a push sends
  // (P4-06; the hub's summary says where it is).
  async entriesOfDeviceAbove(deviceId: string, seq: number): Promise<JournalEntry[]> {
    const all = await this.allEntries();
    return all
      .filter((entry) => entry.deviceId === deviceId && entry.deviceSeq > seq)
      .sort((a, b) => a.deviceSeq - b.deviceSeq);
  }

  // The highest deviceSeq held for every device: this store's own summary (P4-06).
  async deviceWatermarks(): Promise<Map<string, number>> {
    const marks = new Map<string, number>();
    for (const entry of await this.allEntries()) {
      marks.set(entry.deviceId, Math.max(marks.get(entry.deviceId) ?? 0, entry.deviceSeq));
    }
    return marks;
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

  // --- devices (meta, P4-16) -------------------------------------------------------------

  // The association's devices as the hub last listed them (the sync client pulls
  // /sync/devices), kept in the export's shape so the file carries the keys a reader verifies
  // its signatures with. By deviceId; a pulled row replaces the held one (the hub's list is the
  // newest by construction: the pull is by updatedAt).
  async devices(): Promise<ExportDevice[]> {
    const stored = await this.db.get("meta", META_DEVICES);
    if (typeof stored !== "string") {
      return [];
    }
    try {
      const parsed: unknown = JSON.parse(stored);
      return Array.isArray(parsed) ? (parsed as ExportDevice[]) : [];
    } catch {
      return [];
    }
  }

  async mergeDevices(devices: readonly ExportDevice[]): Promise<void> {
    const byId = new Map((await this.devices()).map((device) => [device.deviceId, device]));
    for (const device of devices) {
      byId.set(device.deviceId, withoutUndefined(device));
    }
    const sorted = [...byId.values()].sort((a, b) => (a.deviceId < b.deviceId ? -1 : 1));
    await this.db.put("meta", JSON.stringify(sorted), META_DEVICES);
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
    const tx = this.db.transaction(["incidents", "meta"], "readwrite");
    try {
      const incidents = tx.objectStore("incidents");
      const meta = tx.objectStore("meta");
      const existing = await incidents.get(value.id);
      if (existing !== undefined && (existing.drill === true) !== (value.drill === true)) {
        throw new DrillChangeError(value.id);
      }
      await incidents.put(value);
      // An edit no hub has taken yet (P5-16).
      const edits = await readOwnEdits(meta, META_INCIDENTS_WRITTEN_HERE);
      edits.set(value.id, { content: contentOf(value), pushed: false });
      await saveOwnEdits(meta, META_INCIDENTS_WRITTEN_HERE, edits);
      await tx.done;
    } catch (error) {
      await abortQuietly(tx);
      throw error;
    }
    this.changed("incident", false, [value]);
    return value;
  }

  // An incident from a hub (P4-06): the newest-wins rule of contract/sync-protocol.md — a
  // later updatedAt replaces the held version, an equal one replaces it only when its
  // canonical form sorts higher; anything else is known. A drill flag that differs from the
  // held incident's is refused as it is for a local write. An edit made here that no hub has
  // taken yet wins over whatever a hub sends (P5-16): the stamps compared are hubs' only.
  async mergeIncident(incident: Incident): Promise<MergeOutcome> {
    const value = withoutUndefined(incident);
    assertValid(validateIncident, value, "incident");
    const tx = this.db.transaction(["incidents", "meta"], "readwrite");
    try {
      const incidents = tx.objectStore("incidents");
      const meta = tx.objectStore("meta");
      const existing = await incidents.get(value.id);
      if (existing !== undefined) {
        if ((existing.drill === true) !== (value.drill === true)) {
          throw new DrillChangeError(value.id);
        }
        const edits = await readOwnEdits(meta, META_INCIDENTS_WRITTEN_HERE);
        if (isUnpushed(edits, value.id) || !newerWins(value, existing)) {
          await tx.done;
          return "known";
        }
        if (loseOwnEdit(edits, value)) {
          await saveOwnEdits(meta, META_INCIDENTS_WRITTEN_HERE, edits);
        }
      }
      await incidents.put(value);
      await tx.done;
    } catch (error) {
      await abortQuietly(tx);
      throw error;
    }
    this.changed("incident", true);
    return "accepted";
  }

  // The incidents written after `since` (updatedAt strictly later), for a push.
  async incidentsUpdatedAfter(since: string | null): Promise<Incident[]> {
    const all = await this.allIncidents();
    return since === null
      ? all
      : all.filter((incident) => Date.parse(incident.updatedAt) > Date.parse(since));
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
  // journal note about an edit is the caller's business (register.ts). The row is noted as
  // "written here" and not yet pushed (P5-01, P5-16) until a hub answers the push of it.
  private async writeRegisterEntry(entry: RegisterEntry): Promise<RegisterEntry> {
    const value = withoutUndefined(entry);
    assertValid(validateRegisterEntry, value, "registerEntry");
    const tx = this.db.transaction(["register", "meta"], "readwrite");
    try {
      const register = tx.objectStore("register");
      const meta = tx.objectStore("meta");
      await assertPublicKeyFree(register, value);
      await register.put(value);
      const edits = await readOwnEdits(meta, META_REGISTER_WRITTEN_HERE);
      edits.set(value.id, { content: contentOf(value), pushed: false });
      await saveOwnEdits(meta, META_REGISTER_WRITTEN_HERE, edits);
      await tx.done;
    } catch (error) {
      await abortQuietly(tx);
      throw error;
    }
    this.changed("register", false, [value]);
    return value;
  }

  // A register entry from a hub (P4-06): the newest-wins rule, as for an incident. A key
  // already held by another entry is still refused (one radio is one entry): the hub holds
  // the same rule, so the case is a forked register and is reported, never silently taken.
  // An edit made here that no hub has taken yet wins over whatever a hub sends (P5-16): the
  // stamps compared are hubs' only. Returns the outcome, the version it replaced and
  // `writtenHere`: whether that version was what this device last wrote **and the hub's reads
  // differently** (P5-01, P5-16), so the caller can tell the operator that their edit lost
  // ("updated on another device") — and say nothing when the copy that lost was merely an older
  // one a hub had sent, or when this device's own edit comes back under the hub's stamp.
  async mergeRegisterEntry(
    entry: RegisterEntry,
  ): Promise<{ outcome: MergeOutcome; replaced: RegisterEntry | null; writtenHere: boolean }> {
    const value = withoutUndefined(entry);
    assertValid(validateRegisterEntry, value, "registerEntry");
    const tx = this.db.transaction(["register", "meta"], "readwrite");
    let replaced: RegisterEntry | null = null;
    let writtenHere = false;
    try {
      const register = tx.objectStore("register");
      const meta = tx.objectStore("meta");
      const existing = await register.get(value.id);
      const edits = await readOwnEdits(meta, META_REGISTER_WRITTEN_HERE);
      if (existing !== undefined) {
        if (isUnpushed(edits, value.id) || !newerWins(value, existing)) {
          await tx.done;
          return { outcome: "known", replaced: null, writtenHere: false };
        }
        replaced = existing;
      }
      await assertPublicKeyFree(register, value);
      await register.put(value);
      if (replaced !== null) {
        writtenHere = loseOwnEdit(edits, value);
        if (writtenHere) {
          await saveOwnEdits(meta, META_REGISTER_WRITTEN_HERE, edits);
        }
      }
      await tx.done;
    } catch (error) {
      await abortQuietly(tx);
      throw error;
    }
    this.changed("register", true);
    return { outcome: "accepted", replaced, writtenHere };
  }

  // The register entries written after `since` (updatedAt strictly later), for a push.
  async registerUpdatedAfter(since: string | null): Promise<RegisterEntry[]> {
    const all = await this.allRegisterEntries();
    return since === null
      ? all
      : all.filter((entry) => Date.parse(entry.updatedAt) > Date.parse(since));
  }

  // --- this device's own edits and the hub's stamps (P5-16) -------------------------------

  // The incidents and register entries edited here that no hub has answered a push of: a
  // push offers them whatever their `updatedAt` says (a client's clock decides nothing).
  async unpushedIncidents(): Promise<Incident[]> {
    const tx = this.db.transaction(["incidents", "meta"], "readonly");
    const edits = await readOwnEdits(tx.objectStore("meta"), META_INCIDENTS_WRITTEN_HERE);
    const all = await tx.objectStore("incidents").getAll();
    await tx.done;
    return all.filter((incident) => isUnpushed(edits, incident.id));
  }

  async unpushedRegister(): Promise<RegisterEntry[]> {
    const tx = this.db.transaction(["register", "meta"], "readonly");
    const edits = await readOwnEdits(tx.objectStore("meta"), META_REGISTER_WRITTEN_HERE);
    const all = await tx.objectStore("register").getAll();
    await tx.done;
    return all.filter((entry) => isUnpushed(edits, entry.id));
  }

  // A hub answered a push (the contract's `stamped`): each row it names takes the hub's
  // `updatedAt` and is no longer "not yet pushed" — provided it still is the version that was
  // sent (`sent`: id → the `updatedAt` it went out with). A row edited again while the push
  // was under way keeps its own stamp and stays unpushed; the next push carries it. Nothing is
  // announced to the listeners: what the row says has not changed.
  async adoptStamps(stamps: readonly HubStamp[], sent: ReadonlyMap<string, string>): Promise<void> {
    if (stamps.length === 0) {
      return;
    }
    const tx = this.db.transaction(["incidents", "register", "meta"], "readwrite");
    try {
      const meta = tx.objectStore("meta");
      const incidentEdits = await readOwnEdits(meta, META_INCIDENTS_WRITTEN_HERE);
      const registerEdits = await readOwnEdits(meta, META_REGISTER_WRITTEN_HERE);
      for (const stamp of stamps) {
        const edits = stamp.kind === "incident" ? incidentEdits : registerEdits;
        const held =
          stamp.kind === "incident"
            ? await tx.objectStore("incidents").get(stamp.id)
            : await tx.objectStore("register").get(stamp.id);
        if (held === undefined || held.updatedAt !== sent.get(stamp.id)) {
          continue;
        }
        if (stamp.kind === "incident") {
          const stamped: Incident = { ...(held as Incident), updatedAt: stamp.updatedAt };
          assertValid(validateIncident, stamped, "incident");
          await tx.objectStore("incidents").put(stamped);
        } else {
          const stamped: RegisterEntry = { ...(held as RegisterEntry), updatedAt: stamp.updatedAt };
          assertValid(validateRegisterEntry, stamped, "registerEntry");
          await tx.objectStore("register").put(stamped);
        }
        const own = edits.get(stamp.id);
        if (own !== undefined) {
          edits.set(stamp.id, { content: own.content, pushed: true });
        }
      }
      await saveOwnEdits(meta, META_INCIDENTS_WRITTEN_HERE, incidentEdits);
      await saveOwnEdits(meta, META_REGISTER_WRITTEN_HERE, registerEdits);
      await tx.done;
    } catch (error) {
      await abortQuietly(tx);
      throw error;
    }
  }

  // Rows a hub will not be offered again (P5-16): the ones it refused — each stays here as it
  // is, and the next version a hub sends replaces it — or, with no ids, every row (P5-15: the
  // hub moved to another association, and what was written under the old one is not its).
  async settleOwnEdits(ids: { incidents: readonly string[]; register: readonly string[] } | null) {
    const tx = this.db.transaction("meta", "readwrite");
    try {
      for (const [key, list] of [
        [META_INCIDENTS_WRITTEN_HERE, ids?.incidents ?? null],
        [META_REGISTER_WRITTEN_HERE, ids?.register ?? null],
      ] as const) {
        const edits = await readOwnEdits(tx.store, key);
        for (const [id, own] of edits) {
          if (list === null || list.includes(id)) {
            edits.set(id, { content: own.content, pushed: true });
          }
        }
        await saveOwnEdits(tx.store, key, edits);
      }
      await tx.done;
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

    const tx = this.db.transaction(["register", "meta"], "readwrite");
    try {
      const register = tx.objectStore("register");
      const meta = tx.objectStore("meta");
      for (const value of values) {
        // Earlier adds in this transaction are visible here, so a key repeated within the
        // batch is caught by the same check as one already in the store.
        await assertPublicKeyFree(register, value);
        await register.add(value);
      }
      if (values.length > 0) {
        const edits = await readOwnEdits(meta, META_REGISTER_WRITTEN_HERE);
        for (const value of values) {
          edits.set(value.id, { content: contentOf(value), pushed: false });
        }
        await saveOwnEdits(meta, META_REGISTER_WRITTEN_HERE, edits);
      }
      await tx.done;
    } catch (error) {
      await abortQuietly(tx);
      throw error;
    }
    this.changed("register", false, values);
    return values;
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
  // The devices the hub listed ride along (P4-16), so the file verifies on its own.
  async exportEnvelope(scope?: { drill: boolean }): Promise<Envelope> {
    const tx = this.db.transaction(["incidents", "register", "entries"], "readonly");
    let incidents = await tx.objectStore("incidents").getAll();
    const register = await tx.objectStore("register").getAll();
    let entries = await tx.objectStore("entries").getAll();
    await tx.done;
    const devices = await this.devices();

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
      ...(devices.length > 0 ? { devices } : {}),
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
    this.changed("entry", true);
  }
}

export async function openJournalStore(options: JournalStoreOptions): Promise<JournalStore> {
  const db = await openDatabase(options.name, options.hooks);
  return new JournalStore(db, options);
}
