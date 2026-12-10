// The app's one journal store: the "bcentral" database, this browser's device id (settings)
// and the session clock. Screens import from here; tests open their own store through
// openJournalStore() with a fake IndexedDB.

import { settings, updateSettings } from "../lib/settings.svelte.ts";
import { noteExport } from "../lib/boxGuards.svelte.ts";
import { now } from "../lib/clock.svelte.ts";
import { currentIncidentId, onCurrentIncidentChange } from "../lib/currentIncident.svelte.ts";
import { dbNotice } from "../lib/dbNotice.svelte.ts";
import { loadDeviceKey } from "../lib/deviceKey.ts";
import { openJournalStore, type JournalStore } from "./journalStore.ts";
import { createDrillMode, type DrillMode } from "./drillMode.svelte.ts";
import { downloadEnvelope, downloadText } from "./export.ts";
import { saveRegisterEntry as saveWithNote, sortedByLabel, type SaveResult } from "./register.ts";
import { registerCsv, type RegisterImportPreview } from "./registerCsv.ts";
import {
  importRegister as importWithNote,
  registerCsvFilename,
  type ImportResult,
} from "./registerImport.ts";
import { recordByHand as recordWithStoreByHand, type RecordInput } from "./record.ts";
import {
  closeIncident as closeWithStore,
  createIncident as createWithStore,
  openOperations as openWithStore,
  reopenIncident as reopenWithStore,
  type OpenOperation,
} from "./incidents.ts";
import { appendCorrection, appendNote } from "./manual.ts";
import { lastHeardFrom } from "./journalView.ts";
import {
  closePoint as closePointWithStore,
  openPoint as openPointWithStore,
  reopenPoint as reopenPointWithStore,
} from "./points.ts";
import {
  assignContact as assignWithStore,
  releaseContact as releaseWithStore,
} from "./assignments.ts";
import { recordHandover } from "./handover.ts";
import { language } from "../i18n/index.svelte.ts";
import type { Incident, JournalEntry, NewRegisterEntry, RegisterEntry } from "./types.ts";

export const DATABASE_NAME = "bcentral";

let opening: Promise<JournalStore> | undefined;

// Every entry this device writes is signed with its device key (P4-16, lib/entrySignature.ts):
// the key lives in the store's own `meta`, so the signer reads it from the store it signs for.
// Null while this browser has no key (nothing is recorded before enrolment anyway).
async function signWithDeviceKey(message: string): Promise<string | null> {
  if (opening === undefined) {
    return null;
  }
  const key = await loadDeviceKey(await opening);
  return key === null ? null : await key.sign(message);
}

export function journalStore(): Promise<JournalStore> {
  if (opening === undefined) {
    // The device id is read at every write: the hub mints it at enrolment, after the store
    // is open (P4-06).
    opening = openJournalStore({
      name: DATABASE_NAME,
      deviceId: () => settings.deviceId,
      clock: now,
      sign: signWithDeviceKey,
      // Another tab holding the upgrade back, or asking for a newer one (P5-16): the shell
      // says so across its width.
      hooks: dbNotice.hooks,
    });
  }
  return opening;
}

// --- drill mode (P1-05) ----------------------------------------------------------------

// The current incident as stored, and whether it is a drill: the incident chip and the drill
// tint of the top bar (P2-02) and the window title read it. main.ts starts it.
export const drillMode: DrillMode = createDrillMode({
  store: journalStore,
  incidentId: currentIncidentId,
  onIncidentChange: onCurrentIncidentChange,
});

// Builds, validates and downloads the export file; returns its name. With `scope`, the file
// holds the drills only or the real incidents only (P1-05: the incident switcher passes the
// current incident's kind, so a drill's export never carries the real journal and the real
// journal's export never carries a drill); without it, everything. The download is noted for
// the factory reset, which wants a fresh one (P5-03, lib/boxGuards.svelte.ts).
export async function exportJournal(scope?: { drill: boolean }): Promise<string> {
  const store = await journalStore();
  const envelope = await store.exportEnvelope(scope);
  const filename = downloadEnvelope(envelope);
  noteExport(scope, Date.now());
  return filename;
}

// --- print (P1-04) ----------------------------------------------------------------------

export async function lastPrintAt(): Promise<string | null> {
  const store = await journalStore();
  return await store.lastPrintAt();
}

export async function recordPrint(printedAt: string): Promise<void> {
  const store = await journalStore();
  await store.recordPrint(printedAt);
}

// --- register (P0-03) ------------------------------------------------------------------

export async function listRegister(): Promise<RegisterEntry[]> {
  const store = await journalStore();
  return await store.allRegisterEntries();
}

export async function addRegisterEntry(input: NewRegisterEntry): Promise<RegisterEntry> {
  const store = await journalStore();
  return await store.createRegisterEntry(input);
}

export async function addRegisterEntries(
  inputs: readonly NewRegisterEntry[],
): Promise<RegisterEntry[]> {
  const store = await journalStore();
  return await store.createRegisterEntries(inputs);
}

// An edit: stored, and noted in the current incident when one is open.
export async function saveRegisterEntry(entry: RegisterEntry): Promise<SaveResult> {
  const store = await journalStore();
  return await saveWithNote(store, entry, {
    operator: settings.operatorName.trim(),
    incidentId: currentIncidentId(),
  });
}

// --- register import and export (P1-06) ------------------------------------------------

// A previewed file with no errors: stored, and noted in the current incident when one is open.
export async function importRegisterPreview(
  preview: RegisterImportPreview,
  fileName: string,
): Promise<ImportResult> {
  const store = await journalStore();
  return await importWithNote(store, preview, {
    operator: settings.operatorName.trim(),
    incidentId: currentIncidentId(),
    fileName,
  });
}

// The register as a CSV file, downloaded: every contact by label. Returns the file name.
export async function exportRegisterCsv(): Promise<string> {
  const store = await journalStore();
  const entries = sortedByLabel(await store.allRegisterEntries(), language());
  const filename = registerCsvFilename(store.deviceId, now().timestamp);
  downloadText(filename, registerCsv(entries), "text/csv;charset=utf-8");
  return filename;
}

// --- incidents (P0-05 list/create; P0-07 close/reopen, the incident bar) ----------------

export async function listIncidents(): Promise<Incident[]> {
  const store = await journalStore();
  return await store.allIncidents();
}

// Open or closed, from the entries that refer to the incident (incidents.ts); the switcher
// in the top bar shows it (P2-02).
export async function isIncidentOpen(incidentId: string): Promise<boolean> {
  const store = await journalStore();
  return await store.isIncidentOpen(incidentId);
}

// `drill` is decided here, once (P1-05): the store refuses to change it later. One operation
// is open at a time (P4-14): refused while one is (incidents.ts createIncident).
export async function addIncident(name: string, drill = false): Promise<Incident> {
  const store = await journalStore();
  return await createWithStore(store, {
    name: name.trim(),
    createdBy: settings.operatorName.trim(),
    drill,
  });
}

// The open operations with the time each has been open since, the open one first (P5-27,
// incidents.ts): one by the rule; while a merged journal holds more, the switcher, the journal
// and the board say so.
export async function listOpenOperations(): Promise<OpenOperation[]> {
  const store = await journalStore();
  return await openWithStore(store);
}

export async function closeIncident(incident: Incident, text: string): Promise<JournalEntry> {
  const store = await journalStore();
  return await closeWithStore(store, incident, { operator: settings.operatorName.trim(), text });
}

export async function reopenIncident(incident: Incident, text: string): Promise<JournalEntry> {
  const store = await journalStore();
  return await reopenWithStore(store, incident, { operator: settings.operatorName.trim(), text });
}

// --- manual entries (P0-07) -------------------------------------------------------------

export async function addNote(
  incidentId: string,
  text: string,
  pointId: string | null = null,
): Promise<JournalEntry> {
  const store = await journalStore();
  return await appendNote(store, {
    incidentId,
    operator: settings.operatorName.trim(),
    text,
    pointId,
  });
}

export async function addCorrection(target: JournalEntry, text: string): Promise<JournalEntry> {
  const store = await journalStore();
  return await appendCorrection(store, target, { operator: settings.operatorName.trim(), text });
}

// The New record tab (P3-01): a note, an incoming or an outgoing message by hand, on a
// non-radio transport. An outgoing record is a plain record with no status (P3-07); nothing
// is sent.
export async function recordByHand(input: Omit<RecordInput, "operator">): Promise<JournalEntry> {
  const store = await journalStore();
  return await recordWithStoreByHand(store, { ...input, operator: settings.operatorName.trim() });
}

// --- points (P3-05) ---------------------------------------------------------------------

// A follow-up opened from any entry with a title; one per origin entry (store/points.ts).
export async function openPoint(origin: JournalEntry, title: string): Promise<JournalEntry> {
  const store = await journalStore();
  return await openPointWithStore(store, origin, { operator: settings.operatorName.trim(), title });
}

// Closed with a reason (required); the point stays in the journal, closed, and everybody on it
// is released (P5-03).
export async function closePoint(point: JournalEntry, reason: string): Promise<JournalEntry> {
  const store = await journalStore();
  return await closePointWithStore(store, point, {
    operator: settings.operatorName.trim(),
    reason,
  });
}

export async function reopenPoint(point: JournalEntry): Promise<JournalEntry> {
  const store = await journalStore();
  return await reopenPointWithStore(store, point, { operator: settings.operatorName.trim() });
}

// --- assignments (P4-14) ----------------------------------------------------------------

// A contact assigned to an open point, or released from one: an `assignment` entry each
// (store/assignments.ts); the incoming messages of an assigned radio are tagged with the
// point from then on.
export async function assignContact(
  point: JournalEntry,
  registerEntryId: string,
): Promise<JournalEntry> {
  const store = await journalStore();
  return await assignWithStore(store, point, {
    operator: settings.operatorName.trim(),
    registerEntryId,
  });
}

export async function releaseContact(
  point: JournalEntry,
  registerEntryId: string,
): Promise<JournalEntry> {
  const store = await journalStore();
  return await releaseWithStore(store, point, {
    operator: settings.operatorName.trim(),
    registerEntryId,
  });
}

// When every register entry was last heard from, over the whole journal: a radio's silence
// does not reset when a new incident is opened.
export async function lastHeardByCounterparty(): Promise<Map<string, string>> {
  const store = await journalStore();
  return lastHeardFrom(await store.allEntries());
}

// --- outgoing messages ------------------------------------------------------------------

// A radio message_out is the hub's to write (P4-06, contract/sync-protocol.md: the single
// writer of radio facts): the MeshCore tab, send to all and the status request post to
// `/radio/*` through sync/radio.svelte.ts, and the entries come back through the sync. What
// this device writes by hand is recordByHand above.

export async function entriesForIncident(incidentId: string): Promise<JournalEntry[]> {
  const store = await journalStore();
  return await store.entriesForIncident(incidentId);
}

// --- shift handover (P1-08) ------------------------------------------------------------

// The handover: one note "handover: ‹old› → ‹new›" in the incident, then the operator name in
// the settings (so every entry from now on, and the top bar, carry the new name). The note
// first: a refused note leaves the name as it was. Returns null, and changes nothing, when the
// name did not change.
export async function handOver(incidentId: string, to: string): Promise<JournalEntry | null> {
  const store = await journalStore();
  const note = await recordHandover(store, { incidentId, from: settings.operatorName, to });
  if (note !== null) {
    updateSettings({ operatorName: to.trim() });
  }
  return note;
}

// "Meld status" to one radio is a radio message: the handover page posts it to the hub
// (sync/radio.svelte.ts send with STATUS_REQUEST_BODY).
