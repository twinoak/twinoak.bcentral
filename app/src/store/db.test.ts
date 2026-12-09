// The database's version 3 (P5-03): opening a version 2 database deletes the folder handle and the
// per-recipient counters P4-00 stopped using, and touches nothing else. And what the opener is
// told about other tabs (P5-16): held back by one, or asked by one to let go.

import { setTimeout as sleep } from "node:timers/promises";
import { openDB } from "idb";
import { describe, expect, it } from "vitest";
import { createDbNotice } from "../lib/dbNotice.svelte.ts";
import { uniqueDatabaseName } from "../test-support/testStore.ts";
import { loadWalkthrough } from "../test-support/walkthrough.ts";
import { DATABASE_VERSION, META_DEVICE_SEQ, META_LAST_PRINT_AT, openDatabase } from "./db.ts";

const HANS = "01JB8ZK3QX9V2M4N6P8R0T2W50";

describe("the database's version 3 (P5-03)", () => {
  it("drops the folder handle and the seqNo counters of a version 2 database and keeps the rest", async () => {
    const name = uniqueDatabaseName();
    const { entries, register, incidents } = loadWalkthrough();
    const old = await openDB(name, 2, {
      upgrade(db) {
        db.createObjectStore("incidents", { keyPath: "id" });
        const contacts = db.createObjectStore("register", { keyPath: "id" });
        contacts.createIndex("by-publicKey", "publicKey", { unique: true });
        const journal = db.createObjectStore("entries", { keyPath: "id" });
        journal.createIndex("by-incidentId", "incidentId");
        journal.createIndex("by-counterpartyId", "counterpartyId");
        journal.createIndex("by-refersTo", "refersTo");
        journal.createIndex("by-dedupeKey", "dedupeKey", { unique: true });
        db.createObjectStore("meta");
      },
    });
    for (const entry of entries) {
      await old.put("entries", entry);
    }
    for (const contact of register) {
      await old.put("register", contact);
    }
    for (const incident of incidents) {
      await old.put("incidents", incident);
    }
    await old.put("meta", 41, META_DEVICE_SEQ);
    await old.put("meta", "2026-10-28T20:00:00Z", META_LAST_PRINT_AT);
    await old.put("meta", "{}", "sync.https://gvf.box.bcentral.dk");
    await old.put("meta", { kind: "directory", name: "journal" }, "journalFolder");
    await old.put("meta", 3, `seqNo:${HANS}`);
    await old.put("meta", 7, "seqNo:01JB8ZK3QX9V2M4N6P8R0T2W70");
    old.close();

    const db = await openDatabase(name);
    expect(DATABASE_VERSION).toBe(3);
    expect(db.version).toBe(3);
    expect((await db.getAllKeys("meta")).sort()).toEqual([
      META_DEVICE_SEQ,
      META_LAST_PRINT_AT,
      "sync.https://gvf.box.bcentral.dk",
    ]);
    expect(await db.get("meta", META_DEVICE_SEQ)).toBe(41);
    expect(await db.count("entries")).toBe(entries.length);
    expect(await db.count("register")).toBe(register.length);
    expect(await db.count("incidents")).toBe(incidents.length);
    expect(await db.getFromIndex("register", "by-publicKey", register[0]?.publicKey ?? "")).toEqual(
      register[0],
    );
    db.close();
  });

  it("a new database opens at version 3 with an empty meta", async () => {
    const db = await openDatabase(uniqueDatabaseName());
    expect(db.version).toBe(3);
    expect(await db.getAllKeys("meta")).toEqual([]);
    db.close();
  });
});

// Two tabs and an upgrade (P5-16), with fake-indexeddb's own `blocked` and `versionchange`
// events: the database one version ahead of a tab stands for the next version of the app.
describe("an old tab and a database upgrade (P5-16)", () => {
  it("blocked: a tab that keeps its connection holds the upgrade back, and the notice stays until the upgrade has run", async () => {
    const name = uniqueDatabaseName();
    (await openDatabase(name)).close();
    // A tab on an app version that does not answer `versionchange`: it keeps its connection.
    const oldTab = await openDB(name);
    const notice = createDbNotice();
    expect(notice.notice()).toBeNull();
    const opening = openDatabase(name, notice.hooks, DATABASE_VERSION + 1);
    await sleep(50);
    expect(notice.notice()).toBe("blocked");
    // Still held back a moment later; the other tab is closed (or reloaded) and the upgrade runs.
    await sleep(50);
    expect(notice.notice()).toBe("blocked");
    oldTab.close();
    const db = await opening;
    expect(db.version).toBe(DATABASE_VERSION + 1);
    expect(notice.notice()).toBeNull();
    db.close();
  });

  it("versionchange: the old tab closes its connection so the upgrade runs, and says it can only be reloaded", async () => {
    const name = uniqueDatabaseName();
    const oldNotice = createDbNotice();
    const oldTab = await openDatabase(name, oldNotice.hooks);
    await oldTab.put("meta", 41, META_DEVICE_SEQ);
    expect(oldNotice.notice()).toBeNull();
    // The new tab is not held back: no `blocked`, the database opens.
    const newNotice = createDbNotice();
    const db = await openDatabase(name, newNotice.hooks, DATABASE_VERSION + 1);
    expect(db.version).toBe(DATABASE_VERSION + 1);
    expect(newNotice.notice()).toBeNull();
    expect(await db.get("meta", META_DEVICE_SEQ)).toBe(41);
    // The old tab's connection is closed: it says so, for good, and reads nothing more.
    expect(oldNotice.notice()).toBe("superseded");
    await expect(oldTab.get("meta", META_DEVICE_SEQ)).rejects.toThrow();
    oldNotice.hooks.onOpened?.();
    expect(oldNotice.notice()).toBe("superseded");
    db.close();
  });

  it("an open nobody holds back says nothing", async () => {
    const notice = createDbNotice();
    const db = await openDatabase(uniqueDatabaseName(), notice.hooks);
    expect(notice.notice()).toBeNull();
    db.close();
  });
});
