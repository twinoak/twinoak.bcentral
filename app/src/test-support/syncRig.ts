// A browser, two hubs and the sync stack for the sync tests (P4-06): the box the app was
// loaded from, the internet hub it announces, a store on fake-indexeddb, the auth and the sync
// client over the fake fetch and fake streams, and a clock the tests move with vi.setSystemTime.

import { setImmediate as nextTurn, setTimeout as realSleep } from "node:timers/promises";
import { createHubClient, type HubClient } from "../sync/hubClient.ts";
import { createAuth, type Auth } from "../sync/auth.svelte.ts";
import { hubList, type KnownHub } from "../sync/hubs.ts";
import type { RadioState } from "../sync/radioTypes.ts";
import { createSyncClient, type SyncClient, type SyncNotice } from "../sync/syncClient.svelte.ts";
import type { JournalStore } from "../store/journalStore.ts";
import type { JournalEntry } from "../store/types.ts";
import { FakeBrowser, FakeHub } from "./fakeHub.ts";
import { openTestStore, steppingClock } from "./testStore.ts";

export const BOX = "https://gvf.box.bcentral.dk";
export const NET = "https://hub.bcentral.dk";
export const BOX_ID = "01JEJ00000000000000000B0X1";
export const NET_ID = "01JEJ00000000000000000N3T1";
export const CODE = "483920";

export interface SyncRig {
  box: FakeHub;
  net: FakeHub;
  browser: FakeBrowser;
  store: JournalStore;
  auth: Auth;
  sync: SyncClient;
  deviceId: () => string;
  additionalHubs: string[];
  radioStates: { hub: KnownHub; state: RadioState }[];
  notices: SyncNotice[];
  // Every heartbeat the sync client handed on (P5-01: the board's clock).
  heartbeats: { hub: KnownHub; at: string; receivedAt: number }[];
  // The origins a card let this browser in on, in order (P5-01: auth's onLoggedIn).
  loggedIn: string[];
  log: string[];
  // Every fetch the hub clients made, as it was made (P5-29: the push of a hidden page leaves in
  // the same turn, with keepalive).
  fetches: { url: string; method: string; keepalive: boolean }[];
  client: (origin: string) => HubClient;
  // Enrols the browser on the box with the invitation code: the test's "a device at the table".
  enrol: () => Promise<void>;
  // Lets the pending store work and microtasks run.
  settle: (turns?: number) => Promise<void>;
}

export async function syncRig(options: { now?: () => number } = {}): Promise<SyncRig> {
  const now = options.now ?? (() => Date.now());
  const box = new FakeHub({ origin: BOX, role: "box", name: "gvf", hubId: BOX_ID });
  const net = new FakeHub({
    origin: NET,
    role: "internet",
    name: "hub",
    hubId: NET_ID,
    hasRadio: false,
  });
  box.now = now;
  net.now = now;
  box.peers = [{ url: NET, role: "internet", name: "hub", hubId: NET_ID }];
  net.peers = [{ url: BOX, role: "box", name: "gvf", hubId: BOX_ID }];
  const browser = new FakeBrowser([box, net]);
  let deviceId = "";
  let deviceName = "";
  // Signed with the device key, as the app's store is (P4-16): the fake hubs verify.
  const store = await openTestStore({
    deviceId: () => deviceId,
    clock: steppingClock(now()),
    sign: true,
  });
  const fetches: { url: string; method: string; keepalive: boolean }[] = [];
  const browserFetch = browser.fetch();
  const fetch: typeof browserFetch = (input, init) => {
    fetches.push({ url: input, method: init.method ?? "GET", keepalive: init.keepalive === true });
    return browserFetch(input, init);
  };
  const clients = new Map<string, HubClient>();
  const client = (origin: string): HubClient => {
    let held = clients.get(origin);
    if (held === undefined) {
      held = createHubClient(origin, { fetch, timeoutMs: 1_000 });
      clients.set(origin, held);
    }
    return held;
  };
  let hubsJson: string | null = null;
  // The app's wiring (sync/index.ts, P5-01): a card that lets the browser in runs a round, and
  // the heartbeats go where a test can read them.
  const rounds: { sync: SyncClient | null } = { sync: null };
  const heartbeats: { hub: KnownHub; at: string; receivedAt: number }[] = [];
  const loggedIn: string[] = [];
  const auth = createAuth({
    origin: BOX,
    client,
    store: async () => store,
    deviceId: () => deviceId,
    deviceName: () => deviceName,
    setEnrolled: (id, _origin, name) => {
      deviceId = id;
      deviceName = name;
    },
    now,
    readHubs: () => hubsJson,
    writeHubs: (json) => {
      hubsJson = json;
    },
    onLoggedIn: (origin) => {
      loggedIn.push(origin);
      void rounds.sync?.syncNow();
    },
    subtle: crypto.subtle,
  });
  const additionalHubs: string[] = [];
  const radioStates: { hub: KnownHub; state: RadioState }[] = [];
  const notices: SyncNotice[] = [];
  const log: string[] = [];
  const sync = createSyncClient({
    store: async () => store,
    deviceId: () => deviceId,
    hubs: () => hubList(BOX, auth.announcedHubs(), additionalHubs),
    client,
    ensureSession: auth.ensureSession,
    association: (origin) => auth.me(origin)?.associationId ?? null,
    refreshHubs: auth.refreshMe,
    openStream: browser.openStream(),
    now,
    onRadio: (hub, state) => radioStates.push({ hub, state }),
    onNotice: (notice) => notices.push(notice),
    onHeartbeat: (hub, at, receivedAt) => heartbeats.push({ hub, at, receivedAt }),
    log: (line) => log.push(line),
  });
  rounds.sync = sync;
  // The store's work runs on setImmediate (not faked), the signature on a worker thread: a
  // few event-loop turns and a little real time (node:timers is not the faked global).
  const settle = async (turns = 40) => {
    for (let i = 0; i < turns; i++) {
      await nextTurn();
      if (i % 8 === 7) {
        await realSleep(2);
      }
    }
  };
  return {
    box,
    net,
    browser,
    store,
    auth,
    sync,
    deviceId: () => deviceId,
    additionalHubs,
    radioStates,
    notices,
    heartbeats,
    loggedIn,
    log,
    fetches,
    client,
    enrol: async () => {
      box.mintInvitation(CODE, new Date(now() + 5 * 60_000).toISOString());
      const ok = await auth.enrol(CODE, "Test browser");
      if (!ok) {
        throw new Error(`enrol failed: ${auth.reason() ?? "?"}`);
      }
    },
    settle,
  };
}

// A mesh message_in as the box writes it (its own deviceId and deviceSeq), valid against the
// schema.
export function boxIncoming(
  incidentId: string,
  deviceSeq: number,
  text: string,
  at: string,
): JournalEntry {
  return {
    id: `01JEJ0000000000000000${String(deviceSeq).padStart(5, "0")}`.replace(/[ILOU]/g, "X"),
    incidentId,
    deviceId: BOX_ID,
    deviceSeq,
    timestamp: at,
    clockTrust: "unknown",
    operator: "hub",
    type: "message_in",
    transport: "mesh",
    counterpartyId: "01JB8ZK3QX9V2M4N6P8R0T2W50",
    text,
    dedupeKey: deviceSeq.toString(16).padStart(64, "0"),
  };
}

export function radioState(connection: RadioState["state"], at: string): RadioState {
  return {
    connected: connection === "connected" || connection === "blind",
    state: connection,
    reason: connection === "disconnected" ? "lost" : null,
    lastHeardAt: at,
    blindAfterSeconds: 900,
    selfInfo: null,
    clockDriftSeconds: null,
    companionClock: null,
    contacts: null,
    queue: {
      phase: "idle",
      waiting: [],
      sending: null,
      active: null,
      nextTransmissionAt: null,
      gapSeconds: 10,
      batches: [],
      errors: {},
    },
    heldMessages: 0,
    at,
  };
}
