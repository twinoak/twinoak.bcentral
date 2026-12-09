// The IndexedDB layout, through idb. Four object stores: the three the contract defines, keyed
// by their ULID, and `meta` for this device's running counter and the time of the last print
// (out-of-line string keys).
// The entry indexes are the ones the journal screen and the radio need: by incident, by
// counterparty, by what an entry refers to, and the dedupe key (unique: the same incoming
// message is never stored twice). The register has one index, by public key, unique: one
// radio is one register entry (P0-03); a contact without a radio has no key and is simply
// not in the index (P3-06).

import { openDB, type DBSchema, type IDBPDatabase } from "idb";
import type { Incident, JournalEntry, RegisterEntry } from "./types.ts";

// 1: P0-02 layout. 2: P0-03 adds the unique by-publicKey index on register. 3: P5-03 deletes what
// P4-00 stopped using from `meta`: the folder handle and the per-recipient counters.
export const DATABASE_VERSION = 3;

// The dropped keys of `meta`: the folder handle of P0-06 and one counter per recipient, the
// prefix followed by the register entry's id.
const DROPPED_JOURNAL_FOLDER = "journalFolder";
const DROPPED_SEQ_NO_PREFIX = "seqNo:";

export const META_DEVICE_SEQ = "deviceSeq";
// ISO timestamp of the last print of the journal (P1-04: "since last print").
export const META_LAST_PRINT_AT = "lastPrintAt";
// This browser's device key pair (P4-06, lib/deviceKey.ts): the CryptoKey objects themselves,
// the private one non-extractable, stored by the browser as such — the one way a key can live
// in a browser without any script ever reading its bytes.
export const META_DEVICE_KEY = "deviceKey";
// The sync client's watermarks for one hub origin (P4-06, sync/watermarks.ts), as JSON under
// `sync.<origin>`: they belong to the store they describe, so a wiped store loses them too.
export const META_SYNC_PREFIX = "sync.";
// The association's devices as the hub last listed them (P4-16), as JSON: a map from deviceId
// to the export's device shape (types.ts ExportDevice), so an export carries the keys a reader
// verifies its signatures with.
export const META_DEVICES = "devices";
// What this device last wrote of each register entry (P5-01; the shape since P5-16), as a JSON
// object by id: the content it wrote — the row's canonical form without `updatedAt` — and
// whether a hub has answered a push of it. The "written here" flag of the local row is `pushed:
// false`: an edit a hub has not taken yet, which wins over anything pulled; the content is what
// a version from a hub is compared with before the operator is told that their edit lost. The
// row itself is the contract's shape and carries nothing of its own, so this lives beside it.
export const META_REGISTER_WRITTEN_HERE = "registerWrittenHere";
// The same for the incidents (P5-16).
export const META_INCIDENTS_WRITTEN_HERE = "incidentsWrittenHere";
// What a hub refused of this device's pushes and has not taken since (P5-24, sync/refused.ts),
// as a JSON list: each object's kind, id, time and text, the hub's reason and when it refused.
// A refused entry on this list is not offered again by itself, so the list outlives the page.
export const META_REFUSED = "refused";

// The device key as `meta` holds it: the pair, and the device id the hub minted at enrolment.
export interface StoredDeviceKey {
  privateKey: CryptoKey;
  publicKey: CryptoKey;
}

// What `meta` holds: the counter is a number, the last print time and the watermarks strings,
// the device key its pair. Each key has one type; `counter()` reads a counter key.
export type MetaValue = number | string | StoredDeviceKey;

// A counter key's value: 0 while the key is absent. A counter key never holds anything but a
// number; anything else is treated as absent rather than silently used in arithmetic.
export function counter(value: MetaValue | undefined): number {
  return typeof value === "number" ? value : 0;
}

export interface JournalDb extends DBSchema {
  incidents: { key: string; value: Incident };
  register: {
    key: string;
    value: RegisterEntry;
    indexes: {
      "by-publicKey": string;
    };
  };
  entries: {
    key: string;
    value: JournalEntry;
    indexes: {
      "by-incidentId": string;
      "by-counterpartyId": string;
      "by-refersTo": string;
      "by-dedupeKey": string;
    };
  };
  meta: { key: string; value: MetaValue };
}

export type JournalDatabase = IDBPDatabase<JournalDb>;

// What the opener is told about other tabs (P5-16, P5-03's follow-up). IndexedDB upgrades a
// database only when no other connection is open on it:
//   onBlocked     this open waits for an upgrade that a tab on the old version holds back;
//   onOpened      the database is open (the upgrade, if any, has run);
//   onSuperseded  another tab wants a newer version: this connection has been closed so that
//                 tab's upgrade can run, and this page can only be reloaded.
export interface DatabaseHooks {
  onBlocked?: () => void;
  onOpened?: () => void;
  onSuperseded?: () => void;
}

// `version` is DATABASE_VERSION everywhere but in the tests of the hooks, which need a
// database one version ahead of a tab.
export async function openDatabase(
  name: string,
  hooks: DatabaseHooks = {},
  version = DATABASE_VERSION,
): Promise<JournalDatabase> {
  const db = await openDB<JournalDb>(name, version, {
    blocked() {
      hooks.onBlocked?.();
    },
    // A `versionchange` on this connection: close it, or the other tab's upgrade never runs.
    blocking(_currentVersion, _blockedVersion, event) {
      (event.target as IDBDatabase | null)?.close();
      hooks.onSuperseded?.();
    },
    // Runs once per browser, from whatever version is on disk (0 for a new database) up to
    // DATABASE_VERSION; each step is applied in order.
    async upgrade(db, oldVersion, _newVersion, tx) {
      if (oldVersion < 1) {
        db.createObjectStore("incidents", { keyPath: "id" });
        db.createObjectStore("register", { keyPath: "id" });
        const entries = db.createObjectStore("entries", { keyPath: "id" });
        entries.createIndex("by-incidentId", "incidentId");
        entries.createIndex("by-counterpartyId", "counterpartyId");
        entries.createIndex("by-refersTo", "refersTo");
        entries.createIndex("by-dedupeKey", "dedupeKey", { unique: true });
        db.createObjectStore("meta");
      }
      if (oldVersion < 2) {
        tx.objectStore("register").createIndex("by-publicKey", "publicKey", { unique: true });
      }
      if (oldVersion < 3) {
        const meta = tx.objectStore("meta");
        for (const key of await meta.getAllKeys()) {
          if (key === DROPPED_JOURNAL_FOLDER || key.startsWith(DROPPED_SEQ_NO_PREFIX)) {
            await meta.delete(key);
          }
        }
      }
    },
  });
  hooks.onOpened?.();
  return db;
}
