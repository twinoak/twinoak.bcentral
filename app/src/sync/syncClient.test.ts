// The sync client against two mocked hubs (P4-06): the order of a round, the push watermark,
// the pull from the client's watermark, events applied live, the backoff and the failover rule,
// watermarks per hub, entries written on the fallback reaching the primary through the mocked
// peer sync, the return to the primary, the login gate, the heartbeat watchdog.

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { loadDeviceKey } from "../lib/deviceKey.ts";
import {
  ADMIN_PASSWORD,
  DEFAULT_ASSOCIATION,
  FakeHub,
  STAFF_PASSWORD,
} from "../test-support/fakeHub.ts";
import {
  BOX,
  BOX_ID,
  boxIncoming,
  NET,
  NET_ID,
  radioState,
  syncRig,
  type SyncRig,
} from "../test-support/syncRig.ts";
import { openTestStore, steppingClock } from "../test-support/testStore.ts";
import { META_REFUSED } from "../store/db.ts";
import { closeIncident } from "../store/incidents.ts";
import type { StoreChange } from "../store/journalStore.ts";
import type { Envelope } from "../store/types.ts";
import { hubList } from "./hubs.ts";
import { createHubRadio, RadioActionError } from "./radio.svelte.ts";
import { loadRefused } from "./refused.ts";
import { createSyncClient, KEEPALIVE_BODY_LIMIT, type SyncNotice } from "./syncClient.svelte.ts";
import { loadWatermarks } from "./watermarks.ts";

const START = Date.parse("2026-10-28T19:00:00Z");
const at = (seconds: number) => new Date(START + seconds * 1000).toISOString();

describe("the sync client", () => {
  let rig: SyncRig;

  beforeEach(async () => {
    vi.useFakeTimers({
      toFake: ["setTimeout", "clearTimeout", "setInterval", "clearInterval", "Date"],
    });
    vi.setSystemTime(START);
    rig = await syncRig();
    await rig.auth.start();
    await rig.enrol();
  });

  afterEach(async () => {
    rig.sync.stop();
    await rig.settle();
    rig.store.close();
    vi.useRealTimers();
  });

  it("the first round: the register and the incidents before the entries, then the push, then the stream from eventSeq", async () => {
    const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    await rig.store.appendEntry({
      incidentId: incident.id,
      operator: "Thomas",
      type: "note",
      text: "første",
    });
    // The box holds a radio message of its own and a contact added at the table.
    rig.box.holdRegister(
      {
        id: "01JB8ZK3QX9V2M4N6P8R0T2W50",
        label: "Hans",
        publicKey: "a".repeat(64),
        origin: "issued",
        createdAt: at(-3600),
        createdOnDevice: BOX_ID,
        updatedAt: at(-60),
      },
      false,
    );
    rig.box.hold(boxIncoming(incident.id, 1, "Nr 4 tørt nu", at(-30)), false);

    rig.sync.start();
    await rig.settle();

    expect(rig.sync.phase()).toBe("live");
    expect(rig.sync.activeHub()?.origin).toBe(BOX);
    expect(rig.sync.activeHub()?.role).toBe("box");
    const paths = rig.box
      .paths()
      .filter((p) => p.startsWith("GET /sync") || p.startsWith("POST /sync"));
    expect(paths).toEqual([
      "GET /sync/summary",
      "GET /sync/register",
      "GET /sync/devices",
      "GET /sync/since",
      "POST /sync/entries",
    ]);
    // Pulled: Hans and the box's message; pushed: the note and the incident.
    expect((await rig.store.getRegisterEntry("01JB8ZK3QX9V2M4N6P8R0T2W50"))?.label).toBe("Hans");
    expect((await rig.store.allEntries()).map((e) => e.type).sort()).toEqual([
      "message_in",
      "note",
    ]);
    expect(rig.box.incidents.has(incident.id)).toBe(true);
    expect(
      [...rig.box.entries.values()].some((e) => e.type === "note" && e.deviceId === rig.deviceId()),
    ).toBe(true);
    expect(rig.sync.stats()).toMatchObject({ pulled: 1, pushed: 2, pendingPush: 0, rejected: 0 });
    // From the summary's eventSeq (0: the box published nothing before this round), so the
    // push's own events come back and are known.
    expect(rig.browser.openedStreams).toEqual([`${BOX}/events?lastEventId=0`]);
    expect(rig.box.streams.size).toBe(1);
    const marks = await loadWatermarks(rig.store, BOX);
    expect(marks.devices[BOX_ID]).toBe(1);
    expect(marks.registerSince).toBe(at(-60));
    expect(marks.pushedSince).toBe(incident.updatedAt);
  });

  it("the push watermark: a second round pushes only what is new, and a local write pushes by itself", async () => {
    const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    rig.sync.start();
    await rig.settle();
    const pushes = () => rig.box.requestsTo("/sync/entries");
    expect(pushes()).toHaveLength(1);
    await rig.sync.syncNow();
    await rig.settle();
    // Nothing new: no push at all.
    expect(pushes()).toHaveLength(1);
    await rig.store.appendEntry({
      incidentId: incident.id,
      operator: "Thomas",
      type: "note",
      text: "anden",
    });
    rig.sync.localWrite();
    expect(rig.sync.stats().pendingPush).toBe(1);
    await vi.advanceTimersByTimeAsync(300);
    await rig.settle();
    expect(pushes()).toHaveLength(2);
    const envelope = pushes()[1]!.body as { entries: { text?: string }[]; incidents: unknown[] };
    expect(envelope.entries.map((e) => e.text)).toEqual(["anden"]);
    expect(envelope.incidents).toEqual([]);
    expect(rig.sync.stats().pendingPush).toBe(0);
  });

  // P5-29 (docs/open-questions.md 4.45): a write in the last 300 ms before the page went stayed
  // on the device. Hidden, the page sends what it holds in that same turn, with keepalive.
  it("a page that is hidden pushes a local write at once, with keepalive, before any timer runs", async () => {
    const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    rig.sync.start();
    await rig.settle();
    expect(rig.box.requestsTo("/sync/entries")).toHaveLength(1);
    const closed = await rig.store.appendEntry({
      incidentId: incident.id,
      operator: "Thomas",
      type: "note",
      text: "skrevet lige før låget gik i",
    });
    rig.sync.localWrite();
    // The store's work runs (the push is made ready); the fake timers do not move, so the
    // 300 ms timer has not run.
    await rig.settle();
    expect(rig.box.requestsTo("/sync/entries")).toHaveLength(1);
    const before = rig.fetches.length;

    rig.sync.pageHidden();
    // In the same turn, before any await: the push, with keepalive.
    expect(rig.fetches.slice(before)).toEqual([
      { url: `${BOX}/sync/entries`, method: "POST", keepalive: true },
    ]);
    // `pagehide` after `visibilitychange` sends nothing more.
    rig.sync.pageHidden();
    expect(rig.fetches.slice(before)).toHaveLength(1);
    await rig.settle();
    expect(rig.box.entries.has(closed.id)).toBe(true);
    const pushed = rig.box.requestsTo("/sync/entries")[1]!.body as Envelope;
    expect(pushed.entries.map((entry) => entry.text)).toEqual(["skrevet lige før låget gik i"]);
    expect(pushed.incidents).toEqual([]);
    expect(rig.log).toContainEqual(
      expect.stringMatching(/page hidden: pushing 1 objects .* with keepalive/),
    );
    // The page stayed (a tab in the background): a round settled the rest, and the timer that
    // was cleared sends nothing more.
    expect(rig.sync.stats().pendingPush).toBe(0);
    await vi.advanceTimersByTimeAsync(300);
    await rig.settle();
    expect(rig.box.requestsTo("/sync/entries")).toHaveLength(2);
  });

  // WebKit's database reads outlast a frame: a page left in the next frame after the write found
  // no push ready (P5-29's smoke run). The store hands the written objects to the listener, and
  // the push is ready in the write's own turn.
  it("a page hidden in the same turn as the write still pushes it: the store's change carries the objects", async () => {
    const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    rig.sync.start();
    await rig.settle();
    let change: StoreChange | undefined;
    const unsubscribe = rig.store.onChange((each) => {
      if (!each.remote) {
        change = each;
      }
    });
    const closed = await closeIncident(rig.store, incident, {
      operator: "Thomas",
      text: "Strømmen er tilbage",
    });
    unsubscribe();
    expect(change?.written).toEqual([closed]);
    const before = rig.fetches.length;

    // No store work between the write and the event.
    rig.sync.localWrite(change);
    rig.sync.pageHidden();
    expect(rig.fetches.slice(before)).toEqual([
      { url: `${BOX}/sync/entries`, method: "POST", keepalive: true },
    ]);
    await rig.settle();
    expect(rig.box.entries.has(closed.id)).toBe(true);
    const pushed = rig.box.requestsTo("/sync/entries")[1]!.body as Envelope;
    expect(pushed.entries.map((entry) => entry.id)).toEqual([closed.id]);
  });

  it("a hidden page with nothing waiting sends nothing; a push over the keepalive limit goes without it", async () => {
    const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    rig.sync.start();
    await rig.settle();
    const before = rig.fetches.length;
    rig.sync.pageHidden();
    expect(rig.fetches).toHaveLength(before);

    await rig.store.appendEntry({
      incidentId: incident.id,
      operator: "Thomas",
      type: "note",
      text: "x".repeat(KEEPALIVE_BODY_LIMIT),
    });
    rig.sync.localWrite();
    await rig.settle();
    rig.sync.pageHidden();
    expect(rig.fetches.slice(before)).toEqual([
      { url: `${BOX}/sync/entries`, method: "POST", keepalive: false },
    ]);
    expect(rig.log).toContainEqual(
      expect.stringMatching(/page hidden: pushing 1 objects .* without keepalive: over the limit/),
    );
    await rig.settle();
  });

  it("pull since: a device the hub has more of is pulled from the watermark, page by page", async () => {
    const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    rig.box.hold(boxIncoming(incident.id, 1, "en", at(1)), false);
    rig.sync.start();
    await rig.settle();
    for (let seq = 2; seq <= 4; seq++) {
      rig.box.hold(boxIncoming(incident.id, seq, `nr ${seq}`, at(seq)), false);
    }
    // The stream said nothing (the events were held back): the next round pulls from 1.
    await rig.sync.syncNow();
    await rig.settle();
    const since = rig.box.requestsTo("/sync/since").map((r) => r.path);
    expect(since).toEqual([
      `/sync/since?device=${BOX_ID}&seq=0&limit=500`,
      `/sync/since?device=${BOX_ID}&seq=1&limit=500`,
    ]);
    expect((await rig.store.allEntries()).filter((e) => e.type === "message_in")).toHaveLength(4);
    expect((await loadWatermarks(rig.store, BOX)).devices[BOX_ID]).toBe(4);
  });

  it("SSE apply: an entry event lands in the store once, a register event replaces the local copy with a toast, a radio event reaches the radio", async () => {
    const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    const hans = await rig.store.createRegisterEntry({ label: "Hans" });
    rig.sync.start();
    await rig.settle();
    const before = rig.sync.revision();
    rig.box.hold(boxIncoming(incident.id, 1, "live", at(5)));
    await rig.settle();
    expect(rig.sync.revision()).toBeGreaterThan(before);
    expect((await rig.store.allEntries()).filter((e) => e.text === "live")).toHaveLength(1);
    // The same event again (a replay) stores nothing.
    rig.box.publish(
      "entry",
      rig.box.entries.get([...rig.box.entries.keys()].find((k) => k.endsWith("00001"))!),
    );
    await rig.settle();
    expect((await rig.store.allEntries()).filter((e) => e.text === "live")).toHaveLength(1);
    // Another device edits Hans: the newer version wins here and the operator is told.
    rig.box.holdRegister({ ...hans, label: "Hans Jensen", updatedAt: at(120) });
    await rig.settle();
    expect((await rig.store.getRegisterEntry(hans.id))?.label).toBe("Hans Jensen");
    expect(rig.notices).toContainEqual({ kind: "registerReplaced", count: 1 });
    // The radio state goes to the radio store, not the journal.
    rig.box.publish("radio", radioState("connected", at(6)));
    await rig.settle();
    expect(rig.radioStates.map((r) => r.state.state)).toEqual(["connected"]);
    expect(rig.radioStates[0]?.hub.origin).toBe(BOX);
    // The last event id is remembered for the next stream.
    expect((await loadWatermarks(rig.store, BOX)).lastEventId).toBe(rig.box.eventSeq);
  });

  it("backoff: a dead hub is retried after 1 s and 2 s, and after the third failure within 30 s the client moves to the next hub", async () => {
    FakeHub.peerSync(rig.box, rig.net);
    rig.net.knownDevices.add(rig.deviceId());
    rig.box.reachable = false;
    rig.sync.start();
    await rig.settle();
    expect(rig.sync.phase()).toBe("unreachable");
    expect(rig.sync.attempt()).toBe(1);
    expect(rig.sync.nextAttemptAt()).toBe(START + 1000);
    await vi.advanceTimersByTimeAsync(1000);
    await rig.settle();
    expect(rig.sync.attempt()).toBe(2);
    expect(rig.sync.nextAttemptAt()).toBe(START + 1000 + 2000);
    expect(rig.net.requests).toHaveLength(0);
    await vi.advanceTimersByTimeAsync(2000);
    await rig.settle();
    // The third failure: the box is unreachable by the rule, the internet hub takes over.
    expect(rig.sync.phase()).toBe("live");
    expect(rig.sync.activeHub()?.origin).toBe(NET);
    expect(rig.sync.activeHub()?.role).toBe("internet");
    expect(rig.sync.attempt()).toBe(0);
    expect(rig.log.some((line) => line.includes(`${BOX}: unreachable (3 failures`))).toBe(true);
  });

  it("primary down → the fallback within the rule; watermarks per hub; a note written there reaches the primary through the peer sync; primary back → the client returns", async () => {
    const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    rig.box.hold(boxIncoming(incident.id, 1, "fra boksen", at(1)), false);
    rig.sync.start();
    await rig.settle();
    expect(rig.sync.activeHub()?.origin).toBe(BOX);
    // The laptop goes home: the box is gone; the internet hub knows the device from the last
    // peer round and asks for the password once.
    FakeHub.peerSync(rig.box, rig.net);
    rig.box.reachable = false;
    rig.box.dropStreams();
    await rig.settle();
    await vi.advanceTimersByTimeAsync(7_000);
    await rig.settle();
    expect(rig.sync.phase()).toBe("loggedOut");
    expect(rig.sync.activeHub()?.origin).toBe(NET);
    expect(rig.auth.phase()).toBe("password");
    expect(rig.auth.hub()).toBe(NET);
    // The login itself runs the round (P5-01): nobody calls syncNow.
    expect(await rig.auth.loginWithPassword(STAFF_PASSWORD)).toBe(true);
    await rig.settle();
    expect(rig.sync.phase()).toBe("live");
    expect(rig.sync.activeHub()?.origin).toBe(NET);
    expect(rig.notices.some((n) => n.kind === "switchedHub" && n.hub.origin === NET)).toBe(true);
    // Watermarks per hub: the internet hub's say what it holds, the box's are untouched.
    const netMarks = await loadWatermarks(rig.store, NET);
    const boxMarks = await loadWatermarks(rig.store, BOX);
    expect(netMarks.devices[BOX_ID]).toBe(1);
    expect(netMarks.devices[rig.deviceId()]).toBeUndefined();
    expect(boxMarks.devices[BOX_ID]).toBe(1);
    expect(rig.browser.openedStreams.at(-1)?.startsWith(NET)).toBe(true);
    // A note typed at home is pushed to the internet hub …
    await rig.store.appendEntry({
      incidentId: incident.id,
      operator: "Thomas",
      type: "note",
      text: "hjemmefra",
    });
    rig.sync.localWrite();
    await vi.advanceTimersByTimeAsync(300);
    await rig.settle();
    expect([...rig.net.entries.values()].some((e) => e.text === "hjemmefra")).toBe(true);
    expect([...rig.box.entries.values()].some((e) => e.text === "hjemmefra")).toBe(false);
    // … and reaches the box through the hubs' peer sync (P4-12, mocked here).
    FakeHub.peerSync(rig.box, rig.net);
    expect([...rig.box.entries.values()].some((e) => e.text === "hjemmefra")).toBe(true);
    // The box answers again: the probe finds it within 30 s and the client returns.
    rig.box.reachable = true;
    await vi.advanceTimersByTimeAsync(30_000);
    await rig.settle();
    expect(rig.sync.activeHub()?.origin).toBe(BOX);
    expect(rig.sync.phase()).toBe("live");
    expect(rig.log.some((line) => line.includes(`${BOX} answers again`))).toBe(true);
    // The box's round pulled nothing it had not: the note is known there.
    expect((await rig.store.allEntries()).filter((e) => e.text === "hjemmefra")).toHaveLength(1);
  });

  it("the login gate: a hub that wants the password stops the round before the summary", async () => {
    rig.box.sessions.clear();
    rig.box.knownDevices.clear();
    rig.sync.start();
    await rig.settle();
    expect(rig.sync.phase()).toBe("loggedOut");
    expect(rig.auth.phase()).toBe("password");
    expect(rig.box.requestsTo("/sync/summary")).toHaveLength(0);
    expect(rig.sync.activeClient()).not.toBeNull();
    await rig.auth.loginWithPassword(STAFF_PASSWORD);
    await rig.settle();
    expect(rig.sync.phase()).toBe("live");
    expect(rig.box.requestsTo("/sync/summary")).toHaveLength(1);
  });

  it("the radio without a session (P5-16): a logged-out client shows the radio as not known — never the state it last saw — and as it is again after the login", async () => {
    const radio = createHubRadio({
      client: () => rig.sync.activeClient(),
      store: async () => rig.store,
      loggedOut: () => rig.sync.phase() === "loggedOut",
      operator: () => "Thomas",
      now: () => Date.now(),
    });
    rig.sync.start();
    await rig.settle();
    radio.applyState(radioState("connected", at(0)));
    expect(radio.availability()).toBe("ok");
    expect(radio.state()?.state).toBe("connected");
    expect(radio.queue()).not.toBeNull();
    // The session ends (the hub restarted, the staff password changed): the next round is
    // refused at the gate.
    rig.box.sessions.clear();
    rig.box.knownDevices.clear();
    await rig.sync.syncNow();
    await rig.settle();
    expect(rig.sync.phase()).toBe("loggedOut");
    expect(radio.availability()).toBe("loggedOut");
    expect(radio.state()).toBeNull();
    expect(radio.queue()).toBeNull();
    // A state that still arrives changes nothing of that.
    radio.applyState(radioState("blind", at(1)));
    expect(radio.state()).toBeNull();
    await rig.auth.loginWithPassword(STAFF_PASSWORD);
    await rig.settle();
    expect(rig.sync.phase()).toBe("live");
    expect(radio.availability()).toBe("ok");
    expect(radio.state()?.state).toBe("blind");
  });

  it("the restart path (P5-01): a client that ended logged out is live within a second of the login — the staff password, a re-enrolment, a code, the admin password — with no page load and no syncNow from the card", async () => {
    // The staff password: the session is gone and the hub wants the password again.
    rig.box.sessions.clear();
    rig.box.knownDevices.clear();
    rig.sync.start();
    await rig.settle();
    expect(rig.sync.phase()).toBe("loggedOut");
    expect(rig.sync.nextAttemptAt()).toBeNull();
    // Time passes at "not logged in": the client is alive and waits, it does not give up.
    await vi.advanceTimersByTimeAsync(120_000);
    await rig.settle();
    expect(rig.sync.phase()).toBe("loggedOut");
    const loggedInAt = Date.now();
    expect(await rig.auth.loginWithPassword(STAFF_PASSWORD)).toBe(true);
    await vi.advanceTimersByTimeAsync(999);
    await rig.settle();
    expect(rig.sync.phase()).toBe("live");
    expect(rig.sync.lastSyncedAt()).not.toBeNull();
    expect(rig.sync.lastSyncedAt()! - loggedInAt).toBeLessThan(1_000);
    expect(rig.box.streams.size).toBe(1);

    // A rotated key (P4-16): the key store is lost, the id is kept, the card enrols again.
    await rig.store.deleteMeta("deviceKey");
    rig.box.sessions.clear();
    rig.box.dropStreams();
    await rig.settle();
    expect(rig.sync.phase()).toBe("loggedOut");
    expect(rig.auth.phase()).toBe("enrol");
    const id = rig.deviceId();
    rig.box.mintInvitation("555555", new Date(Date.now() + 300_000).toISOString(), id);
    const reEnrolledAt = Date.now();
    expect(await rig.auth.enrol("555555", "Test browser (again)")).toBe(true);
    await vi.advanceTimersByTimeAsync(999);
    await rig.settle();
    expect(rig.deviceId()).toBe(id);
    expect(rig.sync.phase()).toBe("live");
    expect(rig.sync.lastSyncedAt()! - reEnrolledAt).toBeLessThan(1_000);

    // A newcomer with a code: the client started before anyone was let in.
    const newcomer = await syncRig();
    await newcomer.auth.start();
    newcomer.sync.start();
    await newcomer.settle();
    expect(newcomer.sync.phase()).toBe("loggedOut");
    expect(newcomer.auth.phase()).toBe("enrol");
    // Nobody has said what this origin is yet: the hub announces itself to a session.
    expect(newcomer.sync.activeHub()?.role ?? null).toBeNull();
    const joinedAt = Date.now();
    await newcomer.enrol();
    await vi.advanceTimersByTimeAsync(999);
    await newcomer.settle();
    expect(newcomer.sync.phase()).toBe("live");
    // The active hub is the row as announced, so the box's chips and Settings → Box show.
    expect(newcomer.sync.activeHub()?.role).toBe("box");
    expect(newcomer.sync.lastSyncedAt()! - joinedAt).toBeLessThan(1_000);
    expect(newcomer.box.requestsTo("/sync/summary")).toHaveLength(1);
    newcomer.sync.stop();
    await newcomer.settle();
    newcomer.store.close();

    // The first device, with the admin password.
    const first = await syncRig();
    await first.auth.start();
    first.sync.start();
    await first.settle();
    expect(first.sync.phase()).toBe("loggedOut");
    const enrolledAt = Date.now();
    expect(await first.auth.enrolWithAdminPassword(ADMIN_PASSWORD, "Admin laptop")).toBe(true);
    await vi.advanceTimersByTimeAsync(999);
    await first.settle();
    expect(first.sync.phase()).toBe("live");
    expect(first.sync.activeHub()?.role).toBe("box");
    expect(first.sync.lastSyncedAt()! - enrolledAt).toBeLessThan(1_000);
    first.sync.stop();
    await first.settle();
    first.store.close();
  });

  it("flush (P5-01): a radio action right after a local write waits for the push, so the hub knows the incident it names; with nothing pending it asks for nothing", async () => {
    rig.sync.start();
    await rig.settle();
    const radio = createHubRadio({
      client: () => rig.sync.activeClient(),
      store: async () => rig.store,
      flush: () => rig.sync.flush(),
      operator: () => "Thomas",
      now: () => Date.now(),
    });
    const requests = () =>
      rig.box
        .paths()
        .filter((p) => p === "POST /sync/entries" || p === "POST /radio/send")
        .join(", ");
    // Nothing pending: flush is a no-op (no round, no request).
    const before = rig.box.requests.length;
    await rig.sync.flush();
    expect(rig.box.requests.length).toBe(before);

    // An incident created a moment ago, and Send at once — inside the 300 ms of the coalesced
    // push. The fake hub has no radio route (404 not_found), which is all this test needs: the
    // order of the two requests, and what the hub held when the action reached it.
    const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    rig.sync.localWrite();
    expect(rig.box.incidents.has(incident.id)).toBe(false);
    const sending = radio
      .send({ incidentId: incident.id, counterpartyId: "01JB8ZK3QX9V2M4N6P8R0T2W50", text: "x" })
      .catch((error: unknown) => error);
    await rig.settle();
    const refusal = await sending;
    expect(requests()).toBe("POST /sync/entries, POST /radio/send");
    expect(rig.box.incidents.has(incident.id)).toBe(true);
    // The hub holds the incident, so the 404 is not about it: the plain sentence stands.
    expect(refusal).toBeInstanceOf(RadioActionError);
    expect((refusal as RadioActionError).code).toBe("not_found");
    // The coalesced push was taken over by the flush: no second push 300 ms later.
    await vi.advanceTimersByTimeAsync(300);
    await rig.settle();
    expect(rig.box.requestsTo("/sync/entries")).toHaveLength(1);

    // A write that lands while a round is under way is pushed by one more round before the
    // action goes out.
    const second = await rig.store.createIncident({
      name: "Øvelse",
      createdBy: "Thomas",
      drill: true,
    });
    const round = rig.sync.syncNow();
    rig.sync.localWrite();
    await rig.sync.flush();
    await round;
    await rig.settle();
    expect(rig.box.incidents.has(second.id)).toBe(true);
  });

  it("a 404 to a send names the incident when the incident is what the hub does not know (P5-01)", async () => {
    rig.sync.start();
    await rig.settle();
    // No flush wired: the action reaches the hub before the push, as it did before P5-01.
    const radio = createHubRadio({
      client: () => rig.sync.activeClient(),
      store: async () => rig.store,
      operator: () => "Thomas",
      now: () => Date.now(),
    });
    const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    const refusal = await radio
      .send({ incidentId: incident.id, counterpartyId: "01JB8ZK3QX9V2M4N6P8R0T2W50", text: "x" })
      .catch((error: unknown) => error);
    expect(refusal).toBeInstanceOf(RadioActionError);
    expect((refusal as RadioActionError).code).toBe("incident_not_found");
    expect((refusal as RadioActionError).details).toMatchObject({
      incidentId: incident.id,
      incidentName: "Strømsvigt",
    });
    const all = await radio
      .sendAll({ incidentId: incident.id, counterpartyIds: [], text: "x" })
      .catch((error: unknown) => error);
    expect((all as RadioActionError).code).toBe("incident_not_found");
  });

  it("the register toast (P5-01): only for an entry this device had written; never for the first pull of a newer version of a copy a hub sent", async () => {
    const hans = {
      id: "01JB8ZK3QX9V2M4N6P8R0T2W50",
      label: "Hans",
      createdAt: at(-3600),
      createdOnDevice: BOX_ID,
      updatedAt: at(-60),
    };
    rig.box.holdRegister(hans, false);
    rig.sync.start();
    await rig.settle();
    expect((await rig.store.getRegisterEntry(hans.id))?.label).toBe("Hans");
    const replacedNotices = () => rig.notices.filter((n) => n.kind === "registerReplaced");
    // Someone at the table edits Hans; this device holds the hub's older copy, not its own.
    rig.box.holdRegister({ ...hans, label: "Hans Jensen", updatedAt: at(3600) });
    await rig.settle();
    expect((await rig.store.getRegisterEntry(hans.id))?.label).toBe("Hans Jensen");
    expect(replacedNotices()).toEqual([]);
    // The same in a round (the stream said nothing): still no news.
    rig.box.holdRegister({ ...hans, label: "Hans J.", updatedAt: at(3700) }, false);
    await rig.sync.syncNow();
    await rig.settle();
    expect((await rig.store.getRegisterEntry(hans.id))?.label).toBe("Hans J.");
    expect(replacedNotices()).toEqual([]);
    expect(rig.sync.stats().replaced).toBe(0);
    // This device edits him and the hub takes the edit; another device's later edit then
    // replaces it: the operator is told.
    const mine = await rig.store.putRegisterEntry({
      ...(await rig.store.getRegisterEntry(hans.id))!,
      label: "Hans (mit navn)",
    });
    await rig.sync.syncNow();
    await rig.settle();
    expect(rig.box.register.get(hans.id)?.label).toBe("Hans (mit navn)");
    expect(replacedNotices()).toEqual([]);
    rig.box.holdRegister({ ...mine, label: "Hans (deres navn)", updatedAt: at(7200) }, false);
    await rig.sync.syncNow();
    await rig.settle();
    expect((await rig.store.getRegisterEntry(hans.id))?.label).toBe("Hans (deres navn)");
    expect(replacedNotices()).toEqual([{ kind: "registerReplaced", count: 1 }]);
    // The flag went with the copy that lost: the next edit elsewhere is no news again.
    rig.box.holdRegister({ ...mine, label: "Hans igen", updatedAt: at(7300) });
    await rig.settle();
    expect((await rig.store.getRegisterEntry(hans.id))?.label).toBe("Hans igen");
    expect(replacedNotices()).toHaveLength(1);
  });

  it("the heartbeat's time is handed on, and the device rows are read whole on the first round of a page load (P5-01)", async () => {
    rig.sync.start();
    await rig.settle();
    // The one the hub sends as the stream opens (P5-29; the fake hub too since P5-37).
    expect(rig.heartbeats).toHaveLength(1);
    rig.box.heartbeat();
    await rig.settle();
    expect(rig.heartbeats).toHaveLength(2);
    for (const heartbeat of rig.heartbeats) {
      expect(heartbeat).toMatchObject({ at: new Date(START).toISOString(), receivedAt: START });
      expect(heartbeat.hub.origin).toBe(BOX);
    }
    // The devices as Settings → Hub lists them: the name and who let the device in.
    expect(rig.sync.devices().map((d) => [d.deviceId, d.name, d.enrolledBy.kind])).toEqual([
      [rig.deviceId(), "Test browser", "invitation"],
    ]);
    // A page load later: the watermark says nothing is new, the list is read all the same.
    rig.sync.stop();
    await rig.settle();
    const again = createSyncClient({
      store: async () => rig.store,
      deviceId: () => rig.deviceId(),
      hubs: () => hubList(BOX, rig.auth.announcedHubs(), []),
      client: rig.client,
      ensureSession: rig.auth.ensureSession,
      openStream: rig.browser.openStream(),
      now: () => Date.now(),
      onRadio: () => {},
    });
    expect(again.devices()).toEqual([]);
    again.start();
    await rig.settle();
    expect(again.devices().map((d) => d.name)).toEqual(["Test browser"]);
    const pulls = rig.box.requestsTo("/sync/devices").map((r) => r.path);
    expect(pulls).toEqual(["/sync/devices?limit=500", "/sync/devices?limit=500"]);
    // And then by the watermark again.
    await again.syncNow();
    await rig.settle();
    expect(rig.box.requestsTo("/sync/devices")).toHaveLength(2);
    // A device over the stream joins the list.
    rig.box.publish("device", {
      deviceId: "01JEJ00000000000000000N3T1",
      associationId: "01JEJ00000000000000000GVF1",
      name: "hub",
      role: "hub",
      publicKey: { kty: "EC", crv: "P-256", x: "h".repeat(43), y: "u".repeat(43) },
      enrolledAt: "2026-12-05T10:00:00Z",
      enrolledBy: { kind: "setup" },
      enrolledOnHub: "01JEJ00000000000000000N3T1",
      revoked: false,
      updatedAt: "2026-12-05T10:20:00Z",
    });
    await rig.settle();
    expect(again.devices().map((d) => d.name)).toEqual(["Test browser", "hub"]);
    again.stop();
    await rig.settle();
  });

  it("two missed heartbeats reopen the stream from the last event id; a stream that stays silent reads as stale", async () => {
    rig.sync.start();
    await rig.settle();
    expect(rig.browser.openedStreams).toHaveLength(1);
    rig.box.heartbeat();
    await vi.advanceTimersByTimeAsync(20_000);
    rig.box.heartbeat();
    await vi.advanceTimersByTimeAsync(20_000);
    // Heartbeats kept it open.
    expect(rig.browser.openedStreams).toHaveLength(1);
    expect(rig.sync.freshness(Date.now())).toBe("live");
    // Silence: after 2 × 15 s + the slack the stream is reopened.
    await vi.advanceTimersByTimeAsync(36_000);
    await rig.settle();
    expect(rig.browser.openedStreams).toHaveLength(2);
    expect(rig.browser.openedStreams[1]).toBe(`${BOX}/events?lastEventId=${rig.box.eventSeq}`);
    expect(rig.sync.phase()).toBe("live");
    // Two minutes without a word, and the chip would say stale.
    expect(rig.sync.freshness(Date.now() + 121_000)).toBe("stale");
  });

  it("every hub dead: unreachable, retried with a capped backoff, the hub radio has no client", async () => {
    rig.box.reachable = false;
    rig.net.reachable = false;
    rig.sync.start();
    await rig.settle();
    for (let i = 0; i < 8; i++) {
      await vi.advanceTimersByTimeAsync(30_000);
      await rig.settle();
    }
    expect(rig.sync.phase()).toBe("unreachable");
    expect(rig.sync.activeClient()).toBeNull();
    expect(rig.sync.nextAttemptAt()).not.toBeNull();
    // Both hubs were declared unreachable, and the dead list is walked whole on every retry.
    expect(rig.log.filter((line) => line.includes(`${BOX}: unreachable`))).toHaveLength(1);
    expect(rig.log.filter((line) => line.includes(`${NET}: unreachable`))).toHaveLength(1);
    expect(
      rig.log.filter((line) => line.includes(`${BOX}: still no answer`)).length,
    ).toBeGreaterThan(3);
    expect(
      rig.log.filter((line) => line.includes(`${NET}: still no answer`)).length,
    ).toBeGreaterThan(3);
    // One hub comes back: the next retry finds it.
    rig.net.reachable = true;
    FakeHub.peerSync(rig.box, rig.net);
    rig.net.knownDevices.add(rig.deviceId());
    await vi.advanceTimersByTimeAsync(30_000);
    await rig.settle();
    expect(rig.sync.phase()).toBe("live");
    expect(rig.sync.activeHub()?.origin).toBe(NET);
  });

  it("signed entries (P4-16): the push carries this device's signatures and the hub takes them; the devices are pulled into the store and the export carries their keys", async () => {
    const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    const note = await rig.store.appendEntry({
      incidentId: incident.id,
      operator: "Thomas",
      type: "note",
      text: "signeret",
    });
    expect(note.signature).toMatch(/^[A-Za-z0-9_-]{86}$/);
    rig.sync.start();
    await rig.settle();
    expect(rig.sync.phase()).toBe("live");
    // The fake verifies every pushed entry against the device's key: accepted, none rejected.
    expect(rig.sync.stats()).toMatchObject({ pushed: 2, rejected: 0 });
    expect(rig.box.entries.get(note.id)?.signature).toBe(note.signature);
    // The devices came in the same round, in the export's shape: this browser with its key.
    const devices = await rig.store.devices();
    const me = rig.box.devices.get(rig.deviceId())!;
    expect(devices).toEqual([
      { deviceId: rig.deviceId(), name: "Test browser", role: "staff", publicKey: me.publicKey },
    ]);
    const exported = await rig.store.exportEnvelope();
    expect(exported.devices).toEqual(devices);
    expect(exported.entries.find((e) => e.id === note.id)?.signature).toBe(note.signature);
    expect((await loadWatermarks(rig.store, BOX)).devicesSince).toBe("2026-12-05T10:00:00Z");
    // Nothing new about the devices: the next round does not ask for them again.
    await rig.sync.syncNow();
    await rig.settle();
    expect(rig.box.requestsTo("/sync/devices")).toHaveLength(1);
    // A hub-side change to the row (a re-enrolment moved the key) is pulled on the next round.
    me.previousKeys = [{ ...me.publicKey, validUntil: "2026-12-12T10:10:00Z" }];
    me.publicKey = { kty: "EC", crv: "P-256", x: "n".repeat(43), y: "k".repeat(43) };
    // Later than the fake's enrolment stamp (2026-12-05T10:00:00Z), so the pull sees it.
    me.updatedAt = "2026-12-05T10:10:00Z";
    await rig.sync.syncNow();
    await rig.settle();
    expect(rig.box.requestsTo("/sync/devices")).toHaveLength(2);
    expect((await rig.store.devices())[0]?.previousKeys).toHaveLength(1);
    // A device row over the stream (a peer brought it, someone enrolled) lands in the list too,
    // without a round: the export has its key.
    rig.box.publish("device", {
      deviceId: "01JEJ00000000000000000N3T1",
      associationId: "01JEJ00000000000000000GVF1",
      name: "hub",
      role: "hub",
      publicKey: { kty: "EC", crv: "P-256", x: "h".repeat(43), y: "u".repeat(43) },
      enrolledAt: "2026-12-05T10:00:00Z",
      enrolledBy: { kind: "setup" },
      enrolledOnHub: "01JEJ00000000000000000N3T1",
      revoked: false,
      updatedAt: "2026-12-05T10:20:00Z",
      lastSeenAt: "2026-12-05T10:21:00Z",
    });
    await rig.settle();
    const streamed = (await rig.store.devices()).find(
      (d) => d.deviceId === "01JEJ00000000000000000N3T1",
    );
    expect(streamed).toEqual({
      deviceId: "01JEJ00000000000000000N3T1",
      name: "hub",
      role: "hub",
      publicKey: { kty: "EC", crv: "P-256", x: "h".repeat(43), y: "u".repeat(43) },
    });
  });

  it("a wiped store under a kept device id pulls its own entries back, so the next write continues the run (P4-16)", async () => {
    const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
    await rig.store.appendEntry({
      incidentId: incident.id,
      operator: "Thomas",
      type: "note",
      text: "1",
    });
    await rig.store.appendEntry({
      incidentId: incident.id,
      operator: "Thomas",
      type: "note",
      text: "2",
    });
    rig.sync.start();
    await rig.settle();
    expect(rig.box.summary().devices).toEqual([{ deviceId: rig.deviceId(), maxSeq: 2 }]);
    rig.sync.stop();
    await rig.settle();

    // The browser's storage was wiped; the device id survived and the hub kept it (a
    // re-enrolment with the same key here, for the test's sake: the old store still signs).
    const wiped = await openTestStore({
      deviceId: () => rig.deviceId(),
      clock: steppingClock(START),
      sign: async (message) => {
        const key = await loadDeviceKey(rig.store, crypto.subtle);
        return key === null ? null : await key.sign(message);
      },
    });
    expect(await wiped.lastDeviceSeq()).toBe(0);
    const again = createSyncClient({
      store: async () => wiped,
      deviceId: () => rig.deviceId(),
      hubs: () => hubList(BOX, rig.auth.announcedHubs(), []),
      client: rig.client,
      ensureSession: rig.auth.ensureSession,
      openStream: rig.browser.openStream(),
      now: () => Date.now(),
      onRadio: () => {},
      log: (line) => rig.log.push(line),
    });
    again.start();
    await rig.settle();
    expect(again.phase()).toBe("live");
    // Its own two entries were pulled and the counter caught up …
    expect((await wiped.allEntries()).map((e) => e.deviceSeq).sort()).toEqual([1, 2]);
    expect(await wiped.lastDeviceSeq()).toBe(2);
    expect(rig.log.some((line) => line.includes("own device: the hub holds up to 2"))).toBe(true);
    // … so the next write is number 3, signed, and the hub takes it.
    const next = await wiped.appendEntry({
      incidentId: incident.id,
      operator: "Thomas",
      type: "note",
      text: "3",
    });
    expect(next.deviceSeq).toBe(3);
    again.localWrite();
    await vi.advanceTimersByTimeAsync(300);
    await rig.settle();
    expect(rig.box.entries.has(next.id)).toBe(true);
    expect(rig.box.summary().devices).toEqual([{ deviceId: rig.deviceId(), maxSeq: 3 }]);
    again.stop();
    await rig.settle();
    wiped.close();
  });

  it("the same hub under another association (P5-15): the marks are dropped and the hub is read again; what was written under the old id and never pushed is not offered, is refused and stays here", async () => {
    const adopted = "01JEJ00000000000000000GVF2";
    rig.sync.start();
    await rig.settle();
    expect(rig.sync.phase()).toBe("live");
    const before = await loadWatermarks(rig.store, BOX);
    expect(before.hubId).toBe(BOX_ID);
    expect(before.associationId).toBe(DEFAULT_ASSOCIATION);
    expect(rig.sync.devices()).toHaveLength(1);

    // The browser is away from the box and writes; the box — which holds no journal — is
    // paired meanwhile and takes its internet hub's id. The device keeps its id, key, session.
    rig.sync.stop();
    await rig.settle();
    const old = await rig.store.createIncident({ name: "Før parringen", createdBy: "Thomas" });
    const note = await rig.store.appendEntry({
      incidentId: old.id,
      operator: "Thomas",
      type: "note",
      text: "skrevet under det gamle id",
    });
    expect(rig.box.holdsNoJournal()).toBe(true);
    rig.box.associationId = adopted;
    rig.box.holdRegister(
      {
        id: "01JB8ZK3QX9V2M4N6P8R0T2W50",
        label: "Hans",
        publicKey: "a".repeat(64),
        origin: "issued",
        createdAt: at(-3600),
        createdOnDevice: BOX_ID,
        updatedAt: at(-60),
      },
      false,
    );

    rig.sync.start();
    await rig.settle();
    expect(rig.sync.phase()).toBe("live");
    expect(rig.log.some((line) => line.includes(`became ${adopted}; reading the hub again`))).toBe(
      true,
    );
    // Read again from nothing: the register, the devices.
    expect((await rig.store.getRegisterEntry("01JB8ZK3QX9V2M4N6P8R0T2W50"))?.label).toBe("Hans");
    expect(rig.sync.devices()).toHaveLength(1);
    const after = await loadWatermarks(rig.store, BOX);
    expect(after.associationId).toBe(adopted);
    expect(after.hubId).toBe(BOX_ID);
    expect(after.pushedSince).toBe(old.updatedAt);
    // The old incident was not offered, so its entry was refused — and both stay on the device
    // and in its export.
    const pushes = rig.box.requestsTo("/sync/entries");
    const offered = pushes[pushes.length - 1]!.body as {
      incidents: { id: string }[];
      entries: { id: string }[];
    };
    expect(offered.incidents).toEqual([]);
    expect(offered.entries.map((entry) => entry.id)).toEqual([note.id]);
    expect(rig.box.incidents.has(old.id)).toBe(false);
    expect(rig.box.entries.has(note.id)).toBe(false);
    // P5-25: the client says why, in a sentence of its own, and the refusal of the same round
    // carries it.
    expect(rig.notices.map((notice) => notice.kind)).toEqual(["associationChanged", "rejected"]);
    expect(rig.notices).toContainEqual({
      kind: "rejected",
      count: 1,
      reasons: ["unknown_incident"],
      afterAssociationChange: true,
    });
    const exported = await rig.store.exportEnvelope();
    expect(exported.incidents.map((incident) => incident.id)).toContain(old.id);
    expect(exported.entries.map((entry) => entry.id)).toContain(note.id);

    // What is written from now on belongs to the association the box is in.
    const fresh = await rig.store.createIncident({ name: "Efter parringen", createdBy: "Thomas" });
    rig.sync.localWrite();
    await vi.advanceTimersByTimeAsync(300);
    await rig.settle();
    expect(rig.box.incidents.has(fresh.id)).toBe(true);
    expect(rig.box.incidents.has(old.id)).toBe(false);
    // A round under the same id drops nothing.
    const drops = rig.log.filter((line) => line.includes("reading the hub again")).length;
    await rig.sync.syncNow();
    await rig.settle();
    expect(rig.log.filter((line) => line.includes("reading the hub again"))).toHaveLength(drops);
  });

  it("a live client learns a new hub at once (P5-16): a `peer` event naming a hub not in its list reads /auth/me again — one request, no round — and the list has it", async () => {
    // A box that is not paired yet when the browser is let in.
    rig.sync.stop();
    await rig.settle();
    rig.store.close();
    rig = await syncRig();
    rig.box.peers = [];
    await rig.auth.start();
    await rig.enrol();
    rig.sync.start();
    await rig.settle();
    const origins = () => hubList(BOX, rig.auth.announcedHubs(), []).map((hub) => hub.origin);
    expect(origins()).toEqual([BOX]);
    const me = () => rig.box.requestsTo("/auth/me").length;
    const rounds = () => rig.box.requestsTo("/sync/summary").length;
    const [meBefore, roundsBefore] = [me(), rounds()];
    // The admin pairs the box at the portal: the box announces the hub and says so on the stream.
    const link = { url: NET, role: "internet" as const, name: "hub", hubId: NET_ID };
    const row = { id: "01JEJ00000000000000000PEE1", ...link, syncing: false };
    rig.box.peers.push(link);
    rig.box.publish("peer", row);
    await rig.settle();
    expect(me()).toBe(meBefore + 1);
    expect(rounds()).toBe(roundsBefore);
    expect(origins()).toEqual([BOX, NET]);
    expect(rig.log.some((line) => line.includes(`peer ${NET} is not in the hub list`))).toBe(true);
    // The same row again (a peer round's progress): the hub is in the list, nothing is read.
    rig.box.publish("peer", { ...row, syncing: true });
    await rig.settle();
    expect(me()).toBe(meBefore + 1);
    // And the client fails over to it when the box goes away.
    FakeHub.peerSync(rig.box, rig.net);
    rig.box.reachable = false;
    rig.box.dropStreams();
    await rig.settle();
    await vi.advanceTimersByTimeAsync(7_000);
    await rig.settle();
    expect(rig.sync.activeHub()?.origin).toBe(NET);
  });

  describe("a device's own edits (P5-16)", () => {
    const HANS = "01JB8ZK3QX9V2M4N6P8R0T2W50";
    const replacedNotices = () => rig.notices.filter((n) => n.kind === "registerReplaced");

    it("the local copy takes the hub's stamp when the hub accepts it, and is not offered again", async () => {
      // The hub's clock is a minute and a half ahead of this PC's.
      rig.box.now = () => Date.now() + 90_000;
      const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
      const hans = await rig.store.createRegisterEntry({ label: "Hans" });
      rig.sync.start();
      await rig.settle();
      const push = rig.box.requestsTo("/sync/entries")[0]!;
      expect((push.body as Envelope).register.map((r) => r.updatedAt)).toEqual([hans.updatedAt]);
      const heldContact = rig.box.register.get(hans.id)!;
      const heldIncident = rig.box.incidents.get(incident.id)!;
      expect(heldContact.updatedAt).not.toBe(hans.updatedAt);
      expect(heldIncident.updatedAt).not.toBe(incident.updatedAt);
      expect((await rig.store.getRegisterEntry(hans.id))?.updatedAt).toBe(heldContact.updatedAt);
      expect((await rig.store.getIncident(incident.id))?.updatedAt).toBe(heldIncident.updatedAt);
      // The stamps are ahead of the push watermark's old place: the next round pushes nothing.
      await rig.sync.syncNow();
      await rig.settle();
      expect(rig.box.requestsTo("/sync/entries")).toHaveLength(1);
      expect(rig.sync.stats().pendingPush).toBe(0);
    });

    it("the written-here mark is cleared when the hub accepts: unpushed before the round, not after, and again after the next edit", async () => {
      rig.box.now = () => Date.now() + 90_000;
      const hans = await rig.store.createRegisterEntry({ label: "Hans" });
      const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
      expect((await rig.store.unpushedRegister()).map((r) => r.id)).toEqual([hans.id]);
      expect((await rig.store.unpushedIncidents()).map((i) => i.id)).toEqual([incident.id]);
      rig.sync.start();
      await rig.settle();
      expect(await rig.store.unpushedRegister()).toEqual([]);
      expect(await rig.store.unpushedIncidents()).toEqual([]);
      // An edit whose `updatedAt` is behind the push watermark (the hub's stamp was ahead of
      // this PC's clock) is pushed all the same: unpushed is what decides, not the stamp.
      const held = (await rig.store.getRegisterEntry(hans.id))!;
      const edited = await rig.store.putRegisterEntry({ ...held, label: "Hans Jensen" });
      expect(Date.parse(edited.updatedAt)).toBeLessThan(Date.parse(held.updatedAt));
      expect((await rig.store.unpushedRegister()).map((r) => r.id)).toEqual([edited.id]);
      rig.sync.localWrite();
      await vi.advanceTimersByTimeAsync(300);
      await rig.settle();
      expect(rig.box.register.get(hans.id)?.label).toBe("Hans Jensen");
      expect(await rig.store.unpushedRegister()).toEqual([]);
    });

    it("the toast only when what came back reads differently from what this device last wrote", async () => {
      const hans = await rig.store.createRegisterEntry({ label: "Hans" });
      rig.sync.start();
      await rig.settle();
      // The hub's own echo of the push, and the same content under a later stamp (a peer
      // hub's copy of it): stored, and no news.
      const stamped = rig.box.register.get(hans.id)!;
      rig.box.holdRegister({ ...stamped, updatedAt: at(600) });
      await rig.settle();
      expect((await rig.store.getRegisterEntry(hans.id))?.updatedAt).toBe(at(600));
      expect(replacedNotices()).toEqual([]);
      // Another device's edit: it reads differently, the operator is told — once.
      rig.box.holdRegister({ ...stamped, label: "Hans Jensen", updatedAt: at(1200) });
      await rig.settle();
      expect((await rig.store.getRegisterEntry(hans.id))?.label).toBe("Hans Jensen");
      expect(replacedNotices()).toEqual([{ kind: "registerReplaced", count: 1 }]);
      rig.box.holdRegister({ ...stamped, label: "Hans J.", updatedAt: at(1800) });
      await rig.settle();
      expect(replacedNotices()).toHaveLength(1);
    });

    it("an edit not yet pushed wins here over anything pulled, whatever the stamps say, and the hub takes it", async () => {
      rig.box.holdRegister(
        {
          id: HANS,
          label: "Hans",
          createdAt: at(-3600),
          createdOnDevice: BOX_ID,
          updatedAt: at(-60),
        },
        false,
      );
      rig.sync.start();
      await rig.settle();
      // Edited here; before the push, a version stamped an hour ahead arrives on the stream and
      // another in the next round's pull.
      const mine = await rig.store.putRegisterEntry({
        ...(await rig.store.getRegisterEntry(HANS))!,
        label: "Hans (mit navn)",
      });
      rig.box.holdRegister({ ...mine, label: "Hans (deres navn)", updatedAt: at(3600) });
      await rig.settle();
      expect((await rig.store.getRegisterEntry(HANS))?.label).toBe("Hans (mit navn)");
      rig.box.holdRegister({ ...mine, label: "Hans (et tredje)", updatedAt: at(3700) }, false);
      await rig.sync.syncNow();
      await rig.settle();
      expect((await rig.store.getRegisterEntry(HANS))?.label).toBe("Hans (mit navn)");
      // The push reached the hub after theirs: the hub stamps it past the version it replaces.
      const held = rig.box.register.get(HANS)!;
      expect(held.label).toBe("Hans (mit navn)");
      expect(Date.parse(held.updatedAt)).toBeGreaterThan(Date.parse(at(3700)));
      expect((await rig.store.getRegisterEntry(HANS))?.updatedAt).toBe(held.updatedAt);
      expect(replacedNotices()).toEqual([]);
    });

    it("between two pulled versions the hub's stamps decide, in whatever order they arrive", async () => {
      const version = (label: string, seconds: number) => ({
        id: HANS,
        label,
        createdAt: at(-3600),
        createdOnDevice: BOX_ID,
        updatedAt: at(seconds),
      });
      rig.box.holdRegister(version("anden", 200), false);
      rig.sync.start();
      await rig.settle();
      expect((await rig.store.getRegisterEntry(HANS))?.label).toBe("anden");
      // An older version late on the stream (a replay): the newer stamp stays.
      rig.box.publish("register", version("første", 100));
      await rig.settle();
      expect((await rig.store.getRegisterEntry(HANS))?.label).toBe("anden");
      // The same stamp: the canonical form decides (the contract's tie-break), here for the
      // held one. A later stamp replaces.
      rig.box.publish("register", version("aaa", 200));
      await rig.settle();
      expect((await rig.store.getRegisterEntry(HANS))?.label).toBe("anden");
      rig.box.publish("register", version("tredje", 300));
      await rig.settle();
      expect((await rig.store.getRegisterEntry(HANS))?.label).toBe("tredje");
      // None of them was this device's: no news.
      expect(replacedNotices()).toEqual([]);
    });
  });

  it("what a hub refused is a list (P5-16): kind, time, text and reason, newest first; a refused edit is not offered again, and one the hub takes later leaves the list", async () => {
    const first = await rig.store.createRegisterEntry({ label: "Hans" });
    const second = await rig.store.createRegisterEntry({ label: "Peter" });
    rig.box.refuseRegister.add(first.id);
    rig.box.refuseRegister.add(second.id);
    rig.sync.start();
    await rig.settle();
    expect(rig.sync.rejections()).toEqual([
      {
        id: second.id,
        kind: "register",
        reason: "invalid_schema",
        at: second.updatedAt,
        text: "Peter",
        refusedAt: at(0),
        hub: "gvf",
      },
      {
        id: first.id,
        kind: "register",
        reason: "invalid_schema",
        at: first.updatedAt,
        text: "Hans",
        refusedAt: at(0),
        hub: "gvf",
      },
    ]);
    expect(rig.sync.stats().rejected).toBe(2);
    expect(rig.notices).toContainEqual({
      kind: "rejected",
      count: 2,
      reasons: ["invalid_schema"],
    });
    // Refused is answered: the rows stay here as they are and are not offered again.
    expect(await rig.store.unpushedRegister()).toEqual([]);
    expect((await rig.store.getRegisterEntry(first.id))?.label).toBe("Hans");
    await rig.sync.syncNow();
    await rig.settle();
    expect(rig.box.requestsTo("/sync/entries")).toHaveLength(1);
    expect(rig.sync.stats().rejected).toBe(2);
    // Hans is edited and the hub takes him now: off the list.
    rig.box.refuseRegister.delete(first.id);
    await rig.store.putRegisterEntry({ ...first, label: "Hans Jensen" });
    rig.sync.localWrite();
    await vi.advanceTimersByTimeAsync(300);
    await rig.settle();
    expect(rig.box.register.get(first.id)?.label).toBe("Hans Jensen");
    expect(rig.sync.rejections().map((r) => r.text)).toEqual(["Peter"]);
    expect(rig.sync.stats().rejected).toBe(1);
  });

  describe("an entry the hub refused (P5-24)", () => {
    const pushes = () => rig.box.requestsTo("/sync/entries");
    const offered = (index: number) =>
      (pushes()[index]!.body as Envelope).entries.map((entry) => entry.text);
    const note = async (incidentId: string, text: string) =>
      await rig.store.appendEntry({ incidentId, operator: "Thomas", type: "note", text });
    const written = async () => {
      rig.sync.localWrite();
      await vi.advanceTimersByTimeAsync(300);
      await rig.settle();
    };
    // A second page load: another client over the same database, the first one stopped.
    const reload = async () => {
      rig.sync.stop();
      await rig.settle();
      const notices: SyncNotice[] = [];
      const next = createSyncClient({
        store: async () => rig.store,
        deviceId: rig.deviceId,
        hubs: () => hubList(BOX, rig.auth.announcedHubs(), []),
        client: rig.client,
        ensureSession: rig.auth.ensureSession,
        association: (origin) => rig.auth.me(origin)?.associationId ?? null,
        openStream: rig.browser.openStream(),
        now: () => Date.now(),
        onRadio: () => {},
        onNotice: (notice) => notices.push(notice),
      });
      return { next, notices };
    };

    it("is not counted as waiting to be sent and is not offered again by itself; what is written after it is sent without it", async () => {
      const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
      const refusedNote = await note(incident.id, "afvist");
      rig.box.refuseEntries.add(refusedNote.id);
      rig.sync.start();
      await rig.settle();
      expect(offered(0)).toEqual(["afvist"]);
      expect(rig.sync.rejections()).toEqual([
        {
          id: refusedNote.id,
          kind: "entry",
          reason: "invalid_schema",
          at: refusedNote.timestamp,
          text: "afvist",
          refusedAt: at(0),
          hub: "gvf",
        },
      ]);
      expect(rig.sync.stats()).toMatchObject({ pendingPush: 0, rejected: 1 });
      const told = () => rig.notices.filter((n) => n.kind === "rejected");
      expect(told()).toHaveLength(1);
      // The hub holds nothing of this device, so its summary still says 0 — and the entry is
      // not offered all the same: round after round there is no push at all.
      for (let i = 0; i < 3; i++) {
        await rig.sync.syncNow();
        await rig.settle();
      }
      expect(pushes()).toHaveLength(1);
      expect(rig.sync.stats()).toMatchObject({ pendingPush: 0, rejected: 1 });
      expect(told()).toHaveLength(1);
      // The next entry is counted while it waits, sent alone, and the count is 0 again.
      await note(incident.id, "næste");
      rig.sync.localWrite();
      expect(rig.sync.stats().pendingPush).toBe(1);
      await vi.advanceTimersByTimeAsync(300);
      await rig.settle();
      expect(pushes()).toHaveLength(2);
      expect(offered(1)).toEqual(["næste"]);
      expect(rig.sync.stats()).toMatchObject({ pendingPush: 0, rejected: 1 });
      expect(rig.sync.rejections().map((r) => r.text)).toEqual(["afvist"]);
      // The entry itself stays on the device and in its export.
      expect((await rig.store.exportEnvelope()).entries.map((e) => e.id)).toContain(refusedNote.id);
    });

    it("the list is in the device's database with the time of the refusal: after a reload it reads the same, before any hub answers, and nothing on it is offered", async () => {
      const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
      const contact = await rig.store.createRegisterEntry({ label: "Hans" });
      rig.box.refuseRegister.add(contact.id);
      vi.setSystemTime(START + 90_000);
      const refusedNote = await note(incident.id, "afvist");
      rig.box.refuseEntries.add(refusedNote.id);
      rig.sync.start();
      await rig.settle();
      const before = rig.sync.rejections();
      expect(before.map((r) => [r.kind, r.text, r.refusedAt])).toEqual([
        ["entry", "afvist", at(90)],
        ["register", "Hans", at(90)],
      ]);
      expect(await loadRefused(rig.store)).toEqual(before);
      const sent = pushes().length;

      // The page is loaded again an hour later, and no hub answers at first.
      vi.setSystemTime(START + 3_690_000);
      rig.box.reachable = false;
      rig.net.reachable = false;
      const { next, notices } = await reload();
      try {
        next.start();
        await rig.settle();
        expect(next.rejections()).toEqual(before);
        expect(next.stats()).toMatchObject({ pendingPush: 0, rejected: 2 });
        // The box answers again: a round, and neither the entry nor the contact is offered.
        rig.box.reachable = true;
        await next.syncNow();
        await rig.settle();
        expect(next.phase()).toBe("live");
        expect(pushes()).toHaveLength(sent);
        expect(next.rejections()).toEqual(before);
        expect(next.stats()).toMatchObject({ pendingPush: 0, rejected: 2 });
        expect(notices).toEqual([]);
      } finally {
        next.stop();
        await rig.settle();
      }
    });

    it("“Try again” offers that one entry once more — also after a reload, and when the hub has taken later entries; taken, it leaves the list and the database", async () => {
      const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
      const first = await note(incident.id, "første");
      const second = await note(incident.id, "anden");
      rig.box.refuseEntries.add(first.id);
      rig.box.refuseEntries.add(second.id);
      rig.sync.start();
      await rig.settle();
      // The hub takes a later entry: its summary is past both refused ones now.
      await note(incident.id, "tredje");
      await written();
      expect(offered(1)).toEqual(["tredje"]);
      expect(rig.sync.rejections().map((r) => r.text)).toEqual(["anden", "første"]);

      // Refused once more: one push with that entry alone, the row carries the new time, and
      // the entry is back to waiting for the operator.
      vi.setSystemTime(START + 600_000);
      await rig.sync.retry(first.id);
      await rig.settle();
      expect(pushes()).toHaveLength(3);
      expect(offered(2)).toEqual(["første"]);
      expect(rig.sync.rejections().map((r) => [r.text, r.refusedAt])).toEqual([
        ["anden", at(0)],
        ["første", at(600)],
      ]);
      expect(rig.sync.stats()).toMatchObject({ pendingPush: 0, rejected: 2 });
      await rig.sync.syncNow();
      await rig.settle();
      expect(pushes()).toHaveLength(3);
      // An id that is not a refused entry on the list does nothing.
      await rig.sync.retry("01JEJ0000000000000000N0NE1");
      await rig.sync.retry("");
      await rig.settle();
      expect(pushes()).toHaveLength(3);

      // After a reload, with the hub taking it now: off the list, here and in the database.
      const { next } = await reload();
      try {
        next.start();
        await rig.settle();
        expect(pushes()).toHaveLength(3);
        rig.box.refuseEntries.delete(first.id);
        await next.retry(first.id);
        await rig.settle();
        expect(pushes()).toHaveLength(4);
        expect(offered(3)).toEqual(["første"]);
        expect(rig.box.entries.has(first.id)).toBe(true);
        expect(next.rejections().map((r) => r.text)).toEqual(["anden"]);
        expect((await loadRefused(rig.store)).map((r) => r.text)).toEqual(["anden"]);
        expect(next.stats()).toMatchObject({ pendingPush: 0, rejected: 1 });
        // Once: the entry that was taken is not sent again, the other one not at all.
        await next.syncNow();
        await rig.settle();
        expect(pushes()).toHaveLength(4);
        expect(rig.box.entries.has(second.id)).toBe(false);
        // The last one taken: the list is gone from the database.
        rig.box.refuseEntries.delete(second.id);
        await next.retry(second.id);
        await rig.settle();
        expect(next.rejections()).toEqual([]);
        expect(await rig.store.getMeta(META_REFUSED)).toBeUndefined();
      } finally {
        next.stop();
        await rig.settle();
      }
    });
  });

  describe("the refused list, third round (P5-28)", () => {
    const pushes = () => rig.box.requestsTo("/sync/entries");
    const sent = (index: number) => pushes()[index]!.body as Envelope;
    const hubName = () => rig.sync.activeHub()?.name ?? null;

    it("a refusal without an id names the list and the place: that object goes on the list once and is not offered again — three rounds, one row, one push of it", async () => {
      const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
      const unreadNote = await rig.store.appendEntry({
        incidentId: incident.id,
        operator: "Thomas",
        type: "note",
        text: "uden id",
      });
      const contact = await rig.store.createRegisterEntry({ label: "Hans" });
      rig.box.refuseUnread.add(unreadNote.id);
      rig.box.refuseUnread.add(contact.id);
      rig.sync.start();
      await rig.settle();
      // The hub answered with the place, not the id.
      expect(pushes()).toHaveLength(1);
      expect(sent(0).entries.map((entry) => entry.id)).toEqual([unreadNote.id]);
      expect(rig.box.refuseUnread.size).toBe(2);
      for (let i = 0; i < 3; i++) {
        await rig.sync.syncNow();
        await rig.settle();
      }
      // One push carried them, and none since.
      const carrying = pushes().filter(
        (push) =>
          (push.body as Envelope).entries.some((entry) => entry.id === unreadNote.id) ||
          (push.body as Envelope).register.some((entry) => entry.id === contact.id),
      );
      expect(carrying).toHaveLength(1);
      expect(pushes()).toHaveLength(1);
      // One row each, under this device's id of the object, with what it says.
      expect(
        rig.sync
          .rejections()
          .map((r) => [r.kind, r.id, r.text, r.reason])
          .sort((a, b) => (a[0]! < b[0]! ? -1 : 1)),
      ).toEqual([
        ["entry", unreadNote.id, "uden id", "invalid_schema"],
        ["register", contact.id, "Hans", "invalid_schema"],
      ]);
      expect((await loadRefused(rig.store)).map((r) => r.id).sort()).toEqual(
        [unreadNote.id, contact.id].sort(),
      );
      expect(rig.sync.stats()).toMatchObject({ pendingPush: 0, rejected: 2 });
      expect(await rig.store.unpushedRegister()).toEqual([]);
      // And "Try again" offers it, once.
      rig.box.refuseUnread.delete(unreadNote.id);
      await rig.sync.retry(unreadNote.id);
      await rig.settle();
      expect(pushes()).toHaveLength(2);
      expect(sent(1).entries.map((entry) => entry.id)).toEqual([unreadNote.id]);
      expect(rig.box.entries.has(unreadNote.id)).toBe(true);
      expect(rig.sync.rejections().map((r) => r.id)).toEqual([contact.id]);
    });

    it("each row names the hub that refused it, by the name its row in the list of hubs carries; a row written before has none", async () => {
      const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
      const refusedNote = await rig.store.appendEntry({
        incidentId: incident.id,
        operator: "Thomas",
        type: "note",
        text: "afvist",
      });
      rig.box.refuseEntries.add(refusedNote.id);
      rig.sync.start();
      await rig.settle();
      expect(hubName()).not.toBeNull();
      expect(rig.sync.rejections().map((r) => r.hub)).toEqual([hubName()]);
      expect((await loadRefused(rig.store)).map((r) => r.hub)).toEqual([hubName()]);

      // A list stored before P5-28: its row reads as it is, with no hub.
      const old = {
        id: "01JEJ0000000000000000P0RE1",
        kind: "entry",
        reason: "hub_only",
        at: at(-60),
        text: "før",
        refusedAt: at(-30),
      };
      await rig.store.putMeta(META_REFUSED, JSON.stringify([old]));
      expect(await loadRefused(rig.store)).toEqual([old]);
      expect("hub" in (await loadRefused(rig.store))[0]!).toBe(false);
    });

    it("“Try again” on a refused incident and a refused register entry offers each once (4.40): taken, it leaves the list; refused again, the row moves", async () => {
      const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
      const contact = await rig.store.createRegisterEntry({ label: "Hans" });
      rig.box.refuseIncidents.add(incident.id);
      rig.box.refuseRegister.add(contact.id);
      rig.sync.start();
      await rig.settle();
      expect(
        rig.sync
          .rejections()
          .map((r) => r.kind)
          .sort(),
      ).toEqual(["incident", "register"]);
      await rig.sync.syncNow();
      await rig.settle();
      expect(pushes()).toHaveLength(1);

      // The incident, refused once more: one push with it alone, the row carries the new time.
      vi.setSystemTime(START + 600_000);
      await rig.sync.retry(incident.id);
      await rig.settle();
      expect(pushes()).toHaveLength(2);
      expect(sent(1).incidents.map((item) => item.id)).toEqual([incident.id]);
      expect(sent(1).register).toEqual([]);
      expect(rig.sync.rejections().find((r) => r.kind === "incident")?.refusedAt).toBe(at(600));
      await rig.sync.syncNow();
      await rig.settle();
      expect(pushes()).toHaveLength(2);

      // Now the hub takes both, one "Try again" each.
      rig.box.refuseIncidents.delete(incident.id);
      rig.box.refuseRegister.delete(contact.id);
      await rig.sync.retry(contact.id);
      await rig.settle();
      expect(pushes()).toHaveLength(3);
      expect(sent(2).register.map((item) => item.id)).toEqual([contact.id]);
      expect(sent(2).incidents).toEqual([]);
      expect(rig.box.register.get(contact.id)?.label).toBe("Hans");
      expect(rig.sync.rejections().map((r) => r.kind)).toEqual(["incident"]);
      await rig.sync.retry(incident.id);
      await rig.settle();
      expect(pushes()).toHaveLength(4);
      expect(rig.box.incidents.has(incident.id)).toBe(true);
      expect(rig.sync.rejections()).toEqual([]);
      expect(await rig.store.getMeta(META_REFUSED)).toBeUndefined();
      // Once each: nothing more is sent.
      await rig.sync.syncNow();
      await rig.settle();
      expect(pushes()).toHaveLength(4);
    });
  });

  describe("a hub whose store stayed busy (P5-26)", () => {
    const pushes = () => rig.box.requestsTo("/sync/entries");
    const offered = (index: number) =>
      (pushes()[index]!.body as Envelope).entries.map((entry) => entry.text);

    it("a push answered 503 store_unavailable leaves its entries waiting: the next round sends the same ones, and none lands on the refused list", async () => {
      const incident = await rig.store.createIncident({ name: "Strømsvigt", createdBy: "Thomas" });
      rig.sync.start();
      await rig.settle();
      expect(pushes()).toHaveLength(1);
      expect(rig.sync.phase()).toBe("live");

      // Two notes are written, and the hub's store is busy when they are pushed.
      rig.box.storeBusyPushes = 1;
      const first = await rig.store.appendEntry({
        incidentId: incident.id,
        operator: "Thomas",
        type: "note",
        text: "første",
      });
      rig.sync.localWrite();
      await rig.store.appendEntry({
        incidentId: incident.id,
        operator: "Thomas",
        type: "note",
        text: "anden",
      });
      rig.sync.localWrite();
      await vi.advanceTimersByTimeAsync(300);
      await rig.settle();

      // The round failed at the push: nothing was taken, nothing was refused, both wait.
      expect(pushes()).toHaveLength(2);
      expect(offered(1)).toEqual(["første", "anden"]);
      expect(rig.box.entries.size).toBe(0);
      expect(rig.sync.rejections()).toEqual([]);
      expect(await loadRefused(rig.store)).toEqual([]);
      expect(rig.sync.stats()).toMatchObject({ pendingPush: 2, rejected: 0 });
      expect(rig.notices.filter((n) => n.kind === "rejected")).toEqual([]);
      // A failed round of a client that was live: what it shows is stale until the next one.
      expect(rig.sync.phase()).toBe("stale");
      expect(rig.sync.attempt()).toBe(1);
      expect(rig.sync.nextAttemptAt()).toBe(Date.now() + 1000);

      // The next round, by the client's own rule (1 s after the first failure), sends them.
      await vi.advanceTimersByTimeAsync(1000);
      await rig.settle();
      expect(pushes()).toHaveLength(3);
      expect(offered(2)).toEqual(["første", "anden"]);
      expect(rig.sync.phase()).toBe("live");
      expect(rig.sync.activeHub()?.origin).toBe(BOX);
      expect([...rig.box.entries.values()].map((entry) => entry.text)).toEqual(["første", "anden"]);
      expect(rig.box.entries.get(first.id)?.signature).toBeDefined();
      expect(rig.sync.stats()).toMatchObject({ pendingPush: 0, rejected: 0 });
      expect(rig.sync.rejections()).toEqual([]);
      expect(await rig.store.getMeta(META_REFUSED)).toBeUndefined();
      // And nothing is sent a third time.
      await rig.sync.syncNow();
      await rig.settle();
      expect(pushes()).toHaveLength(3);
    });
  });
});
