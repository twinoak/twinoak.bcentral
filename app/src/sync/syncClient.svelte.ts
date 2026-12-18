// The sync client (P4-06; contract/sync-protocol.md "One round, client to hub", "Live events",
// "Client failover"). The browser is one of several clients of the hub: on start, on every
// reconnect and after every local write it runs a round against one hub — the highest in the
// list that is reachable — pulls what it has not seen, pushes what the hub lacks, and keeps
// the event stream open so every screen at the table shows the same journal within a second.
//
// A round: summary → the mutable shapes first (register, incidents; a new iPad has every radio
// and contact before its first entry) → every device's entries above this client's watermark
// for (hub, device) → the push of this device's own entries above the hub's maxSeq for it plus
// the incidents and register entries written since the last push → the stream from the last
// event id. Everything is applied through the store's merge paths (validated, union), so the
// stream can never make the store differ from a pull. Watermarks are per hub (watermarks.ts).
//
// Failure: a request that gets no answer (network, timeout, 5xx) is a failed attempt; the
// client retries the same hub with backoff (1, 2, 4 … s, hubs.ts) until the rule says the hub
// is unreachable — 3 failures within 30 s — then takes the next hub in the list. On a fallback
// hub the higher hubs are probed every 30 s with GET /healthz and the first that answers is
// returned to. A 4xx is an answer: a 401 hands over to the login gate (sync/auth), the rest are
// logged. The state is visible: phase, the active hub, when the last round finished, when the
// next attempt is, how many of this device's entries still wait to be pushed.
//
// Since P5-01: the client stays alive at `loggedOut` — a login or an enrolment (sync/auth's
// onLoggedIn) calls syncNow() and the round runs at once, no page load; flush() runs the pending
// push now and waits for it, so a radio action never names an incident or a contact the hub has
// not been told about; a heartbeat's `at` goes to onHeartbeat (the board's clock); the device
// rows of /sync/devices are kept in memory for Settings → Hub; and a replaced register entry is
// told to the operator only when this device had written it.
//
// Since P5-16: a `peer` event that names a hub the list lacks has /auth/me read again at once
// (one request, no round), so a client that only listens knows the internet hub right after the
// pairing; the push answer's `stamped` moves this device's copies to the hub's stamps, and an
// edit no hub has taken yet is offered whatever its `updatedAt` says; what a hub refused is kept
// as a list — which object, when, what it says, why — for the sync popover.
//
// Since P5-29: after every local write the push is made ready in memory, and pageHidden() — the
// page's `visibilitychange` to hidden and its `pagehide` — sends it in that turn with
// `keepalive`, so a Close pressed just before the lid shuts leaves the tablet; and
// changedElsewhere() has the screens read the store again when another tab of the browser
// stored something.
//
// A factory over injected clients, an EventSource factory and a clock, so the tests run against
// hubs in memory with fake timers; sync/index.ts builds the app's.

import type { HubStamp, JournalStore, StoreChange } from "../store/journalStore.ts";
import type {
  Envelope,
  ExportDevice,
  Incident,
  JournalEntry,
  RegisterEntry,
} from "../store/types.ts";
import type { SessionOutcome } from "./auth.svelte.ts";
import type { Device } from "./boxTypes.ts";
import { HubRequestError, HubUnreachableError, type HubClient } from "./hubClient.ts";
import {
  backoffMs,
  HEARTBEAT_MS,
  higherHubs,
  isUnreachable,
  MISSED_HEARTBEATS,
  nextHub,
  normalizeOrigin,
  PROBE_INTERVAL_MS,
  recordFailure,
  STALE_AFTER_MS,
  type KnownHub,
} from "./hubs.ts";
import type { RadioState } from "./radioTypes.ts";
import { loadRefused, saveRefused } from "./refused.ts";
import {
  emptyWatermarks,
  laterOf,
  loadWatermarks,
  saveWatermarks,
  type HubWatermarks,
} from "./watermarks.ts";

//   idle         not started
//   syncing      a round is under way
//   live         the stream is open and heartbeats arrive
//   stale        connected once, but nothing heard for STALE_AFTER_MS
//   unreachable  no hub in the list answers
//   loggedOut    the hub wants a login first (the gate shows the card)
//   setup        the hub is a box in setup mode; nothing syncs
export type SyncPhase =
  "idle" | "syncing" | "live" | "stale" | "unreachable" | "loggedOut" | "setup";

export interface SyncStats {
  pulled: number;
  pushed: number;
  // What is written here and waits to be sent. An entry a hub refused is not among them
  // (P5-24): it is on the refused list and is offered again only when the operator asks.
  pendingPush: number;
  // How many objects a hub has refused and not taken since (P5-16: rejections().length).
  rejected: number;
  // Register entries whose local version lost to the hub's in the last round (a toast).
  replaced: number;
}

// One object a hub refused (P5-16; the contract's RejectedObject, with what this device holds
// of the object so the operator can tell which one it is).
export interface Rejection {
  // The object's id. When the hub could not read one (`invalid_schema`), the id this device
  // gave the object that stood at the place the hub named (P5-28); empty only when that place
  // held nothing this device sent.
  id: string;
  kind: "entry" | "incident" | "register" | "device";
  // The contract's reason (RejectedObject.reason).
  reason: string;
  // The object's own time — an entry's timestamp, an incident's or a register entry's
  // `updatedAt` as it was sent — or null when the object could not be told by its id.
  at: string | null;
  // What it says: an entry's text, an incident's name, a register entry's label.
  text: string;
  // When the hub refused it, by this device's clock (P5-24); a second refusal moves it.
  refusedAt: string;
  // Which hub refused it (P5-28), by the name the hub announces — the name its row in the
  // list of hubs carries — or its address when it announces none. Absent on rows written
  // before P5-28.
  hub?: string;
}

export type SyncNotice =
  | { kind: "registerReplaced"; count: number }
  // afterAssociationChange: in the round that found the hub under another association (P5-25),
  // so the sentence that says why goes with it.
  | { kind: "rejected"; count: number; reasons: string[]; afterAssociationChange?: true }
  // The hub is the same and its association another (P5-15): what this device keeps about it
  // is dropped and read again; what was written here before stays here (P5-25).
  | { kind: "associationChanged"; hub: KnownHub }
  | { kind: "switchedHub"; hub: KnownHub };

// What the client needs of an EventSource; the browser's and the tests' fake both fit.
export interface StreamLike {
  addEventListener(type: string, listener: (event: MessageEvent<string>) => void): void;
  close(): void;
  onerror: ((event: Event) => void) | null;
}

export interface SyncDeps {
  store: () => Promise<JournalStore>;
  deviceId: () => string;
  // The hubs in priority order, read at every attempt (the list can grow after a login).
  hubs: () => KnownHub[];
  client: (origin: string) => HubClient;
  ensureSession: (origin: string) => Promise<SessionOutcome>;
  // The association a hub serves, as its /auth/me said to this session (P5-15); null when
  // unknown. Read after ensureSession in every round.
  association?: (origin: string) => string | null;
  // /auth/me of `origin` read again, and the hub list taken from it (P5-16): called when a
  // `peer` event names a hub that `hubs()` lacks. One request; not a round.
  refreshHubs?: (origin: string) => Promise<void>;
  openStream: (url: string) => StreamLike;
  now: () => number;
  onRadio: (hub: KnownHub, state: RadioState) => void;
  // The portal's events (P4-10): the `box` status, a `device` as it now reads, a `peer` row.
  onBox?: (hub: KnownHub, status: unknown) => void;
  onDevice?: (hub: KnownHub, device: unknown) => void;
  onPeer?: (hub: KnownHub, peer: unknown) => void;
  // A heartbeat of the stream (P5-01): the hub's `at` and this PC's clock when it arrived.
  onHeartbeat?: (hub: KnownHub, at: string, receivedAt: number) => void;
  onNotice?: (notice: SyncNotice) => void;
  log?: (line: string) => void;
}

export interface SyncClient {
  phase(): SyncPhase;
  activeHub(): KnownHub | null;
  lastSyncedAt(): number | null;
  // When the stream last said something (an event or a heartbeat), or null.
  lastHeardAt(): number | null;
  nextAttemptAt(): number | null;
  attempt(): number;
  stats(): SyncStats;
  // Bumped on every remote change applied to the store; the screens reload on it.
  revision(): number;
  // The phase as it reads at `nowMs`: live turns stale when the stream has been silent.
  freshness(nowMs: number): SyncPhase;
  start(): void;
  stop(): void;
  // A round now (a login succeeded, the operator asked, the browser came back online).
  syncNow(): Promise<void>;
  // A local write: the push runs shortly (coalesced). With the store's change, its objects go
  // into the push kept ready for a hidden page at once (P5-29).
  localWrite(change?: LocalWrite): void;
  // The page is being hidden or left (P5-29: `visibilitychange` to hidden, `pagehide`): what
  // waits to be pushed is sent now, in this turn, with `keepalive` so the request outlives the
  // page — from the push kept ready after every local write, so nothing here waits for the
  // device's database. A visible page keeps its LOCAL_WRITE_DELAY_MS.
  pageHidden(): void;
  // Another tab of this browser stored something in the database this one shares (P5-29): the
  // screens read the store again. This tab's own merges of the same objects say "known" and
  // would not tell them.
  changedElsewhere(): void;
  // The pending push now (P5-01): when a local write has not been pushed yet, a round is run
  // (or the one under way is followed by another) and waited for; with nothing pending it
  // returns at once. A radio action calls it first, so the hub knows what the action names.
  flush(): Promise<void>;
  // The association's devices as the hub lists them at /sync/devices (P5-01: Settings → Hub),
  // by name; empty until the first round of this page load.
  devices(): Device[];
  // What a hub refused and has not taken since (P5-16), newest first by the object's own
  // time. Kept in the device's database (P5-24), so the list is the same after a reload.
  rejections(): Rejection[];
  // "Try again" on a refused object (P5-24 for entries; P5-28 for incidents and register
  // entries): that one object is offered to the hub once more, in a round that is run now and
  // waited for. Taken, it leaves the list; refused again, its row carries the new reason and
  // time and it waits for the next "Try again". An id that is not on the list as an entry, an
  // incident or a register entry does nothing.
  retry(id: string): Promise<void>;
  // The active hub's client, or null while none is reachable.
  activeClient(): HubClient | null;
}

interface SyncSummary {
  hubId: string;
  devices: { deviceId: string; maxSeq: number }[];
  incidentsUpdatedAt: string | null;
  registerUpdatedAt: string | null;
  devicesUpdatedAt: string | null;
  eventSeq: number;
}

interface PushResult {
  accepted: number;
  known: number;
  // `list` and `index` only when `id` is empty (P5-28): where the object stood in the push.
  rejected: {
    id: string;
    kind: Rejection["kind"];
    reason: string;
    list?: "entries" | "incidents" | "register" | "devices";
    index?: number;
  }[];
  // The hub's stamps for the incidents and register entries it now holds (P5-16).
  stamped: HubStamp[];
}

// Newest first by the object's own time; one that has none last; then by id.
function byNewest(a: Rejection, b: Rejection): number {
  const left = a.at === null ? Number.NEGATIVE_INFINITY : Date.parse(a.at);
  const right = b.at === null ? Number.NEGATIVE_INFINITY : Date.parse(b.at);
  if (left !== right) {
    return left > right ? -1 : 1;
  }
  return a.id === b.id ? 0 : a.id > b.id ? -1 : 1;
}

// The rows by id, each once.
function byId<T extends { id: string }>(...lists: T[][]): T[] {
  const seen = new Map<string, T>();
  for (const list of lists) {
    for (const item of list) {
      seen.set(item.id, item);
    }
  }
  return [...seen.values()];
}

// A local write as the store tells it (P5-29): its kind and the objects it stored.
export type LocalWrite = Pick<StoreChange, "kind" | "written">;

// A push kept ready for a page that is being hidden (P5-29): for which hub, how many local
// writes it covers, and the envelope.
interface ReadyPush {
  origin: string;
  writes: number;
  envelope: Envelope;
}

type RoundOutcome = "ok" | "login" | "unreachable" | "setup" | "error";

export const LOCAL_WRITE_DELAY_MS = 300;
// The most a request made with `keepalive` may carry (P5-29). Fetch Standard, "HTTP-network-or-
// cache fetch" (https://fetch.spec.whatwg.org/#http-network-or-cache-fetch), the keepalive step:
// "If the sum of contentLength and inflightKeepaliveBytes is greater than 64 kibibytes, then
// return a network error." A push over it is sent without keepalive: it leaves while the page
// stays, and is the next round's when the page goes first.
export const KEEPALIVE_BODY_LIMIT = 64 * 1024;
export const PAGE_SIZE = 500;
const WATCHDOG_SLACK_MS = 5_000;

function isDeviceRow(value: unknown): value is Device {
  return (
    typeof value === "object" &&
    value !== null &&
    typeof (value as Device).deviceId === "string" &&
    typeof (value as Device).name === "string" &&
    typeof (value as Device).role === "string" &&
    typeof (value as Device).publicKey === "object" &&
    (value as Device).publicKey !== null
  );
}

// The hub's Device row as the export carries it (contract: $defs/device): the id, name and
// role, the current key and the keys earlier enrolments used, the revocation.
export function exportDevice(device: Device): ExportDevice {
  return {
    deviceId: device.deviceId,
    name: device.name,
    role: device.role,
    publicKey: device.publicKey,
    ...(device.previousKeys !== undefined && device.previousKeys.length > 0
      ? { previousKeys: device.previousKeys }
      : {}),
    ...(device.revoked ? { revoked: true } : {}),
  };
}

export function createSyncClient(deps: SyncDeps): SyncClient {
  let phase: SyncPhase = $state("idle");
  let active: KnownHub | null = $state.raw(null);
  let lastSyncedAt: number | null = $state(null);
  let lastHeardAt: number | null = $state(null);
  let nextAttemptAt: number | null = $state(null);
  let attempt = $state(0);
  let stats: SyncStats = $state.raw({
    pulled: 0,
    pushed: 0,
    pendingPush: 0,
    rejected: 0,
    replaced: 0,
  });
  let revision = $state(0);
  // The hub's device rows, whole (the store keeps the export's smaller shape): read in the
  // first round of a page load whatever the watermark says, then kept by the pulls and the
  // `device` events.
  let deviceRows: Device[] = $state.raw([]);
  let devicesRead = false;
  // What a hub refused and has not taken since (P5-16), by kind and id.
  let rejections: Rejection[] = $state.raw([]);
  const refused = new Map<string, Rejection>();
  // The list as the device's database holds it (P5-24), read once per page load: at start(),
  // so it is on the screen before any hub answers, and awaited by every round before its push.
  let restoring: Promise<void> | null = null;
  // The refused objects the operator asked to have offered once more (P5-24, P5-28), by the
  // list's key (`entry:<id>`, `incident:<id>`, `register:<id>`): each leaves the set when a hub
  // has answered a push that carried it.
  const retries = new Set<string>();

  const failures = new Map<string, number[]>();
  // The hubs declared unreachable and not heard from since.
  const down = new Set<string>();
  let started = false;
  // The loop under way, or null: a second caller asks for one more attempt and waits for it.
  let loop: Promise<void> | null = null;
  let wanted = false;
  // Local writes counted, and how many of them a finished push had read: while the two differ
  // something written here has not reached the hub (flush() runs a round then).
  let writes = 0;
  let pushedWrites = 0;
  let retryTimer: ReturnType<typeof setTimeout> | null = null;
  let writeTimer: ReturnType<typeof setTimeout> | null = null;
  let probeTimer: ReturnType<typeof setInterval> | null = null;
  let stream: StreamLike | null = null;
  let streamHub: KnownHub | null = null;
  let watchdog: ReturnType<typeof setTimeout> | null = null;
  let streamWatermarks: HubWatermarks | null = null;
  // What the last round learnt of its hub for the next push (P5-29): how far the hub holds this
  // device's entries, and the watermark of the mutable shapes pushed. Null before the first round.
  let pushBase: { origin: string; hubHas: number; pushedSince: string | null } | null = null;
  // The push as it would leave now, kept ready after every local write so a page that is being
  // hidden can send it in the same turn (P5-29); `writes` is how many local writes it covers.
  let ready: ReadyPush | null = null;
  let preparing: Promise<void> | null = null;
  let prepareAgain = false;
  // The ready push the page sent as it was hidden, until its answer: `pagehide` after
  // `visibilitychange` does not send it twice.
  let sentHidden: ReadyPush | null = null;

  const log = (line: string) => deps.log?.(`sync: ${line}`);

  function bump(patch: Partial<SyncStats>) {
    stats = { ...stats, ...patch };
  }

  function restoreRefused(): Promise<void> {
    restoring ??= (async () => {
      const rows = await loadRefused(await deps.store());
      for (const [index, row] of rows.entries()) {
        // A row a round has written meanwhile is newer than the stored one.
        const key =
          row.id === "" ? `${row.kind}:#${row.refusedAt}:${index}` : `${row.kind}:${row.id}`;
        if (!refused.has(key)) {
          refused.set(key, row);
        }
      }
      rejections = [...refused.values()].sort(byNewest);
      bump({ rejected: rejections.length });
    })().catch((error: unknown) => {
      // Not read: the next caller reads it again.
      restoring = null;
      throw error;
    });
    return restoring;
  }

  function noteDevice(device: Device) {
    const others = deviceRows.filter((row) => row.deviceId !== device.deviceId);
    deviceRows = [...others, device].sort((a, b) =>
      a.name === b.name ? (a.deviceId < b.deviceId ? -1 : 1) : a.name < b.name ? -1 : 1,
    );
  }

  // --- the stream ------------------------------------------------------------------------

  function closeStream() {
    if (watchdog !== null) {
      clearTimeout(watchdog);
      watchdog = null;
    }
    if (stream !== null) {
      stream.close();
      stream = null;
      streamHub = null;
    }
  }

  function armWatchdog() {
    if (watchdog !== null) {
      clearTimeout(watchdog);
    }
    watchdog = setTimeout(
      () => {
        watchdog = null;
        if (stream === null) {
          return;
        }
        log(`stream: ${MISSED_HEARTBEATS} heartbeats missed; reopening`);
        streamLost();
      },
      HEARTBEAT_MS * MISSED_HEARTBEATS + WATCHDOG_SLACK_MS,
    );
  }

  // The stream went away: a failed attempt on its hub, and a round soon.
  function streamLost() {
    const hub = streamHub;
    closeStream();
    if (hub !== null) {
      failures.set(hub.origin, recordFailure(failures.get(hub.origin) ?? [], deps.now()));
    }
    if (phase === "live" || phase === "stale") {
      phase = "stale";
    }
    void syncNow();
  }

  async function persistEventId(hub: KnownHub, id: number) {
    if (streamWatermarks === null || streamHub?.origin !== hub.origin) {
      return;
    }
    streamWatermarks.lastEventId = id;
    await saveWatermarks(await deps.store(), hub.origin, streamWatermarks);
  }

  async function applyEvent(hub: KnownHub, type: string, event: MessageEvent<string>) {
    const heardAt = deps.now();
    lastHeardAt = heardAt;
    armWatchdog();
    const id = Number(event.lastEventId);
    let data: unknown;
    try {
      data = JSON.parse(event.data);
    } catch {
      log(`stream: ${type} with a body that is not JSON`);
      return;
    }
    const store = await deps.store();
    try {
      switch (type) {
        case "entry": {
          if ((await store.mergeEntry(data as JournalEntry)) === "accepted") {
            bump({ pulled: stats.pulled + 1 });
            revision += 1;
          }
          break;
        }
        case "incident":
          if ((await store.mergeIncident(data as Incident)) === "accepted") {
            revision += 1;
          }
          break;
        case "register": {
          const result = await store.mergeRegisterEntry(data as RegisterEntry);
          if (result.outcome === "accepted") {
            revision += 1;
            // Told only when this device had written the copy that lost (P5-01).
            if (result.replaced !== null && result.writtenHere) {
              deps.onNotice?.({ kind: "registerReplaced", count: 1 });
            }
          }
          break;
        }
        case "radio":
          deps.onRadio(hub, data as RadioState);
          break;
        case "box":
          deps.onBox?.(hub, data);
          break;
        case "device":
          // A device row as the hub now holds it (an enrolment, a re-enrolment, a revocation, a
          // row a peer brought): into the store's device list (P4-16: the export's keys), like
          // a pulled one — and to the portal's list.
          if (isDeviceRow(data)) {
            await store.mergeDevices([exportDevice(data)]);
            noteDevice(data);
          }
          deps.onDevice?.(hub, data);
          break;
        case "peer": {
          deps.onPeer?.(hub, data);
          // A hub this client does not have in its list (P5-16: the box was just paired):
          // /auth/me again, now — a client that only listens runs no round to read it in.
          const url = (data as { url?: unknown } | null)?.url;
          const origin = typeof url === "string" ? normalizeOrigin(url) : null;
          if (origin !== null && !deps.hubs().some((known) => known.origin === origin)) {
            log(`stream: peer ${origin} is not in the hub list; reading /auth/me again`);
            await deps.refreshHubs?.(hub.origin);
            refreshActive();
          }
          break;
        }
        case "reset":
          log("stream: reset; a full round before the stream is trusted");
          closeStream();
          void syncNow();
          return;
        case "heartbeat": {
          const beat = data as { at?: unknown } | null;
          if (beat !== null && typeof beat === "object" && typeof beat.at === "string") {
            deps.onHeartbeat?.(hub, beat.at, heardAt);
          }
          break;
        }
        default:
          break;
      }
    } catch (error) {
      log(`stream: ${type} not applied: ${error instanceof Error ? error.message : String(error)}`);
    }
    if (Number.isFinite(id) && id > 0) {
      await persistEventId(hub, id);
    }
  }

  function openStream(hub: KnownHub, afterId: number, marks: HubWatermarks) {
    closeStream();
    const source = deps.openStream(`${hub.origin}/events?lastEventId=${afterId}`);
    stream = source;
    streamHub = hub;
    streamWatermarks = marks;
    for (const type of [
      "entry",
      "incident",
      "register",
      "radio",
      "heartbeat",
      "reset",
      "device",
      "peer",
      "box",
    ]) {
      source.addEventListener(type, (event) => {
        if (stream !== source) {
          return;
        }
        void applyEvent(hub, type, event);
      });
    }
    source.onerror = () => {
      if (stream !== source) {
        return;
      }
      log("stream: error");
      streamLost();
    };
    lastHeardAt = deps.now();
    armWatchdog();
  }

  // --- one round -------------------------------------------------------------------------

  async function pullMutable<T extends { updatedAt: string }>(
    client: HubClient,
    path: string,
    field: "register" | "incidents" | "devices",
    since: string | null,
    apply: (item: T) => Promise<boolean>,
  ): Promise<string | null> {
    let cursor: string | null = null;
    let newest = since;
    do {
      const query = new URLSearchParams();
      if (since !== null) {
        query.set("since", since);
      }
      query.set("limit", String(PAGE_SIZE));
      if (cursor !== null) {
        query.set("next", cursor);
      }
      const page = (await client.get(`${path}?${query.toString()}`)) as Record<string, unknown> & {
        next: string | null;
      };
      const items = (page[field] as T[] | undefined) ?? [];
      for (const item of items) {
        try {
          if (await apply(item)) {
            revision += 1;
          }
        } catch (error) {
          log(`${field}: not applied: ${error instanceof Error ? error.message : String(error)}`);
        }
        newest = laterOf(newest, item.updatedAt);
      }
      cursor = page.next;
    } while (cursor !== null);
    return newest;
  }

  async function pullEntries(
    client: HubClient,
    store: JournalStore,
    deviceId: string,
    from: number,
    to: number,
  ): Promise<number> {
    let seq = from;
    let pulled = 0;
    while (seq < to) {
      const page = (await client.get(
        `/sync/since?device=${deviceId}&seq=${seq}&limit=${PAGE_SIZE}`,
      )) as { entries: JournalEntry[]; nextSeq: number | null };
      for (const entry of page.entries) {
        try {
          if ((await store.mergeEntry(entry)) === "accepted") {
            pulled += 1;
            revision += 1;
          }
        } catch (error) {
          log(
            `entry ${entry.id}: not applied: ${error instanceof Error ? error.message : String(error)}`,
          );
        }
        seq = Math.max(seq, entry.deviceSeq);
      }
      if (page.nextSeq === null) {
        break;
      }
      seq = page.nextSeq;
    }
    return pulled;
  }

  // What a push to a hub carries (the round's, and the one kept ready for a hidden page, P5-29):
  // this device's entries above what the hub holds of it, less those a hub refused unless their
  // key is in `again` ("Try again"); and the mutable shapes written since the last push to this
  // hub, with — whatever their `updatedAt` says — every edit made here that no hub has answered
  // yet (P5-16). One a hub refused is not among them by itself: its edit was settled when it was
  // refused (also when the hub could not read its id, P5-28), so only a new edit or "Try again"
  // offers it.
  async function unpushed(
    store: JournalStore,
    mine: string,
    hubHas: number,
    pushedSince: string | null,
    again: ReadonlySet<string>,
  ): Promise<{ entries: JournalEntry[]; incidents: Incident[]; register: RegisterEntry[] }> {
    const entries =
      mine === ""
        ? []
        : (await store.entriesOfDeviceAbove(mine, hubHas)).filter(
            (entry) => again.has(`entry:${entry.id}`) || !refused.has(`entry:${entry.id}`),
          );
    const incidents = byId(
      await store.incidentsUpdatedAfter(pushedSince),
      await store.unpushedIncidents(),
    );
    const register = byId(
      await store.registerUpdatedAfter(pushedSince),
      await store.unpushedRegister(),
    );
    return { entries, incidents, register };
  }

  function envelopeOf(
    mine: string,
    content: { entries: JournalEntry[]; incidents: Incident[]; register: RegisterEntry[] },
  ): Envelope {
    return {
      format: "bcentral-journal",
      version: 1,
      deviceId: mine,
      exportedAt: new Date(deps.now()).toISOString(),
      incidents: content.incidents,
      register: content.register,
      entries: content.entries,
    };
  }

  // The push kept ready (P5-29): read from the store after a local write, against what the last
  // round learnt of its hub, so the page can send it the moment it is hidden. One at a time; a
  // write while one is read has it read again.
  function prepare(): Promise<void> {
    if (preparing !== null) {
      prepareAgain = true;
      return preparing;
    }
    const mine = (async () => {
      do {
        prepareAgain = false;
        const base = pushBase;
        const device = deps.deviceId();
        if (!started || base === null || device === "") {
          ready = null;
          continue;
        }
        const writesRead = writes;
        const store = await deps.store();
        await restoreRefused();
        const content = await unpushed(store, device, base.hubHas, base.pushedSince, new Set());
        const size = content.entries.length + content.incidents.length + content.register.length;
        // A push that the writes since have made ready in their own turn covers more: kept.
        if (ready !== null && ready.origin === base.origin && ready.writes > writesRead) {
          continue;
        }
        ready =
          size === 0
            ? null
            : { origin: base.origin, writes: writesRead, envelope: envelopeOf(device, content) };
      } while (prepareAgain);
    })();
    preparing = mine
      .catch((error: unknown) => {
        ready = null;
        log(`push not made ready: ${error instanceof Error ? error.message : String(error)}`);
      })
      .finally(() => {
        preparing = null;
      });
    return preparing;
  }

  async function round(hub: KnownHub): Promise<RoundOutcome> {
    const session = await deps.ensureSession(hub.origin);
    if (session === "unreachable") {
      return "unreachable";
    }
    if (session === "setup") {
      return "setup";
    }
    if (session !== "ok") {
      return "login";
    }
    const client = deps.client(hub.origin);
    const store = await deps.store();
    phase = "syncing";
    try {
      const summary = (await client.get("/sync/summary")) as SyncSummary;
      let marks = await loadWatermarks(store, hub.origin);
      // The same hub under another association (P5-15: a box that held no journal took its
      // internet hub's id at pairing). A client is a cache of the hub: what it keeps about this
      // hub is dropped and read again. The incidents and register entries held here now were
      // written while the box had its old id and never reached it — it held none — so they are
      // not offered; the entries written in them are refused `unknown_incident` and stay here,
      // as every rejected object does, and in the export.
      const association = deps.association?.(hub.origin) ?? null;
      let joinedAnother = false;
      if (association !== null) {
        if (
          marks.associationId !== null &&
          marks.associationId !== association &&
          marks.hubId === summary.hubId
        ) {
          log(
            `${hub.origin}: association ${marks.associationId} became ${association}; reading the hub again`,
          );
          let barrier: string | null = null;
          for (const item of [
            ...(await store.incidentsUpdatedAfter(null)),
            ...(await store.registerUpdatedAfter(null)),
          ]) {
            barrier = laterOf(barrier, item.updatedAt);
          }
          marks = { ...emptyWatermarks(), pushedSince: barrier };
          // Nor are they "not yet pushed" any more (P5-16): this hub is not theirs.
          await store.settleOwnEdits(null);
          deviceRows = [];
          devicesRead = false;
          joinedAnother = true;
          deps.onNotice?.({ kind: "associationChanged", hub });
        }
        marks.hubId = summary.hubId;
        marks.associationId = association;
      }
      let replaced = 0;

      // The mutable shapes first: the register and the incidents.
      if (summary.registerUpdatedAt !== null && summary.registerUpdatedAt !== marks.registerSince) {
        marks.registerSince = await pullMutable<RegisterEntry>(
          client,
          "/sync/register",
          "register",
          marks.registerSince,
          async (entry) => {
            const result = await store.mergeRegisterEntry(entry);
            // Counted only when this device had written the copy that lost (P5-01): the first
            // pull of a newer version of a copy that came from a hub is no news.
            if (result.replaced !== null && result.writtenHere) {
              replaced += 1;
            }
            return result.outcome === "accepted";
          },
        );
      }
      if (
        summary.incidentsUpdatedAt !== null &&
        summary.incidentsUpdatedAt !== marks.incidentsSince
      ) {
        marks.incidentsSince = await pullMutable<Incident>(
          client,
          "/sync/incidents",
          "incidents",
          marks.incidentsSince,
          async (incident) => (await store.mergeIncident(incident)) === "accepted",
        );
      }
      // The devices too (P4-16): their keys go into the export, so a reader can verify it.
      // Kept in the store's meta in the export's shape, and whole in memory for Settings → Hub
      // (P5-01): the first round of a page load reads them all, whatever the watermark says.
      if (
        summary.devicesUpdatedAt !== null &&
        (!devicesRead || summary.devicesUpdatedAt !== marks.devicesSince)
      ) {
        marks.devicesSince = await pullMutable<Device>(
          client,
          "/sync/devices",
          "devices",
          devicesRead ? marks.devicesSince : null,
          async (device) => {
            await store.mergeDevices([exportDevice(device)]);
            if (isDeviceRow(device)) {
              noteDevice(device);
            }
            return false;
          },
        );
        devicesRead = true;
      }

      // Then every other device's entries above this client's watermark for (hub, device).
      // This device's own entries are held here already: what the hub has of them is the
      // push's business below — unless the hub holds more of this device than the store does
      // (P4-16: a browser that lost its store and re-enrolled under its old id): then its own
      // entries are pulled, so the counter catches up and the next write continues the run.
      const mine = deps.deviceId();
      let pulled = 0;
      for (const device of summary.devices) {
        if (device.deviceId === mine) {
          const have = await store.lastDeviceSeq();
          if (device.maxSeq > have) {
            log(`own device: the hub holds up to ${device.maxSeq}, this store ${have}; pulling`);
            pulled += await pullEntries(client, store, mine, have, device.maxSeq);
          }
          continue;
        }
        const have = marks.devices[device.deviceId] ?? 0;
        if (device.maxSeq > have) {
          pulled += await pullEntries(client, store, device.deviceId, have, device.maxSeq);
          marks.devices[device.deviceId] = device.maxSeq;
        }
      }

      // The push: this device's entries the hub lacks, and the mutable shapes written since
      // the last push.
      const hubHas = summary.devices.find((device) => device.deviceId === mine)?.maxSeq ?? 0;
      // What is written from here on is the next round's (flush() asks for one).
      const writesRead = writes;
      // An entry a hub refused is not offered again by itself (P5-24): only when the operator
      // pressed "Try again" on its row, and then once — also when the hub's summary has moved
      // past it since.
      await restoreRefused();
      const again = new Set(retries);
      const { entries, incidents, register } = await unpushed(
        store,
        mine,
        hubHas,
        marks.pushedSince,
        again,
      );
      if (mine !== "") {
        for (const key of again) {
          const [kind, id = ""] = key.split(":");
          const listed = refused.has(key);
          if (kind === "entry") {
            if (entries.some((entry) => entry.id === id)) {
              continue;
            }
            const held = await store.getEntry(id);
            if (held !== undefined && held.deviceId === mine && listed) {
              entries.push(held);
              continue;
            }
          } else if (kind === "incident") {
            if (incidents.some((item) => item.id === id)) {
              continue;
            }
            const held = await store.getIncident(id);
            if (held !== undefined && listed) {
              incidents.push(held);
              continue;
            }
          } else if (kind === "register") {
            if (register.some((item) => item.id === id)) {
              continue;
            }
            const held = await store.getRegisterEntry(id);
            if (held !== undefined && listed) {
              register.push(held);
              continue;
            }
          }
          // Not this device's any more, or gone from the list: nothing to offer.
          retries.delete(key);
        }
        entries.sort((a, b) => a.deviceSeq - b.deviceSeq);
      }
      let pushed = 0;
      let rejected = 0;
      // The refusals that may still be sent by themselves: those the list cannot hold by an id.
      let waiting = 0;
      // How far the hub holds this device's entries once this round is over (P5-29: the push
      // kept ready starts above it).
      let hubHolds = hubHas;
      if (entries.length + incidents.length + register.length > 0 && mine !== "") {
        const envelope = envelopeOf(mine, { entries, incidents, register });
        const result = (await client.post("/sync/entries", envelope)) as PushResult;
        const refusedEntries = new Set(
          result.rejected.filter((r) => r.kind === "entry").map((r) => r.id),
        );
        for (const entry of entries) {
          if (!refusedEntries.has(entry.id)) {
            hubHolds = Math.max(hubHolds, entry.deviceSeq);
          }
        }
        pushed = result.accepted;
        rejected = result.rejected.length;
        // The hub's stamps (P5-16): each incident and register entry it holds now takes the
        // `updatedAt` the hub gave it and is no longer an edit waiting for a hub. A refused
        // one stays as it is and is not offered again.
        const sent = new Map<string, string>();
        for (const item of [...incidents, ...register]) {
          sent.set(item.id, item.updatedAt);
        }
        const stamps = Array.isArray(result.stamped) ? result.stamped : [];
        await store.adoptStamps(stamps, sent);
        // Which of the objects sent each refusal names: by its id, or — when the hub could not
        // read one (P5-28) — by the list and the place it stood at in this push. The rest of the
        // round knows it by this device's id.
        const told = result.rejected.map((rejection) => {
          const sentAt = <T extends { id: string }>(list: readonly T[]): T | undefined =>
            rejection.id !== ""
              ? list.find((item) => item.id === rejection.id)
              : rejection.index !== undefined
                ? list[rejection.index]
                : undefined;
          const placed = (list: NonNullable<PushResult["rejected"][number]["list"]>) =>
            rejection.id !== "" || rejection.list === list;
          const entry =
            rejection.kind === "entry" && placed("entries") ? sentAt(entries) : undefined;
          const incident =
            rejection.kind === "incident" && placed("incidents") ? sentAt(incidents) : undefined;
          const contact =
            rejection.kind === "register" && placed("register") ? sentAt(register) : undefined;
          const id =
            rejection.id !== "" ? rejection.id : ((entry ?? incident ?? contact)?.id ?? "");
          return { rejection, id, entry, incident, contact };
        });
        const refusedIds = (kind: Rejection["kind"]) =>
          told.filter((r) => r.rejection.kind === kind && r.id !== "").map((r) => r.id);
        if (rejected > 0) {
          await store.settleOwnEdits({
            incidents: refusedIds("incident"),
            register: refusedIds("register"),
          });
        }
        // The list for the sync popover: what was offered and not refused is off it, what
        // was refused is on it with the object as it was sent.
        const listed = refused.size;
        const refusedAt = new Date(deps.now()).toISOString();
        // Offered and answered: the one more time is used.
        for (const entry of entries) {
          refused.delete(`entry:${entry.id}`);
          retries.delete(`entry:${entry.id}`);
        }
        for (const incident of incidents) {
          refused.delete(`incident:${incident.id}`);
          retries.delete(`incident:${incident.id}`);
        }
        for (const entry of register) {
          refused.delete(`register:${entry.id}`);
          retries.delete(`register:${entry.id}`);
        }
        // The hub by its row in the list as it reads now: this round's own login may be what
        // gave the row its name.
        const hubRow = deps.hubs().find((h) => h.origin === hub.origin) ?? hub;
        const refusedBy = hubRow.name ?? hubRow.origin;
        for (const [index, { rejection, id, entry, incident, contact }] of told.entries()) {
          const row: Rejection = {
            id,
            kind: rejection.kind,
            reason: rejection.reason,
            at:
              rejection.kind === "entry"
                ? (entry?.timestamp ?? null)
                : rejection.kind === "incident"
                  ? (incident?.updatedAt ?? null)
                  : rejection.kind === "register"
                    ? (contact?.updatedAt ?? null)
                    : null,
            text:
              rejection.kind === "entry"
                ? (entry?.text ?? "")
                : rejection.kind === "incident"
                  ? (incident?.name ?? "")
                  : rejection.kind === "register"
                    ? (contact?.label ?? "")
                    : "",
            refusedAt,
            hub: refusedBy,
          };
          if (id === "") {
            // Nothing this device sent stood at the place the hub named: it cannot be told
            // from the next one, so it is one row per refusal and it is not known to be off
            // the list of what waits.
            waiting += 1;
            refused.set(`${rejection.kind}:#${deps.now()}:${index}`, row);
          } else {
            refused.set(`${rejection.kind}:${id}`, row);
          }
        }
        rejections = [...refused.values()].sort(byNewest);
        // Into the device's database before the round is over (P5-24): a reload after this
        // push must not offer the refused entries again.
        if (rejected > 0 || refused.size !== listed) {
          await saveRefused(store, rejections);
        }
        if (rejected > 0) {
          deps.onNotice?.({
            kind: "rejected",
            count: rejected,
            reasons: [...new Set(result.rejected.map((r) => r.reason))],
            ...(joinedAnother ? { afterAssociationChange: true as const } : {}),
          });
        }
        let newest = marks.pushedSince;
        for (const item of [...incidents, ...register]) {
          newest = laterOf(newest, item.updatedAt);
        }
        // The copies now carry the hub's stamps: past those too, or each would be offered
        // once more for being "written since the last push".
        for (const stamp of stamps) {
          newest = laterOf(newest, stamp.updatedAt);
        }
        marks.pushedSince = newest;
        // A rejected entry stays local and on the list, and is not offered again by itself
        // (P5-24): the hub's summary says what it holds of this device, the list what it
        // refused.
      }
      await saveWatermarks(store, hub.origin, marks);
      pushedWrites = writesRead;
      pushBase = { origin: hub.origin, hubHas: hubHolds, pushedSince: marks.pushedSince };
      // What was written during the round is made ready against what the hub holds now.
      if (writes !== pushedWrites) {
        void prepare();
      } else {
        ready = null;
      }

      bump({
        pulled: stats.pulled + pulled,
        pushed: stats.pushed + pushed,
        pendingPush: waiting,
        rejected: rejections.length,
        replaced,
      });
      if (replaced > 0) {
        deps.onNotice?.({ kind: "registerReplaced", count: replaced });
      }
      openStream(hub, marks.lastEventId ?? summary.eventSeq, marks);
      lastSyncedAt = deps.now();
      phase = "live";
      return "ok";
    } catch (error) {
      if (error instanceof HubUnreachableError) {
        log(`${hub.origin}: ${error.message}`);
        return "unreachable";
      }
      if (error instanceof HubRequestError) {
        if (error.status === 401) {
          return "login";
        }
        log(`${hub.origin}: ${error.message}`);
        return "error";
      }
      throw error;
    }
  }

  // --- the loop --------------------------------------------------------------------------

  function clearRetry() {
    if (retryTimer !== null) {
      clearTimeout(retryTimer);
      retryTimer = null;
    }
    nextAttemptAt = null;
  }

  function scheduleRetry() {
    clearRetry();
    attempt += 1;
    const delay = backoffMs(attempt);
    nextAttemptAt = deps.now() + delay;
    retryTimer = setTimeout(() => {
      retryTimer = null;
      nextAttemptAt = null;
      void syncNow();
    }, delay);
  }

  // The active hub changes before its round: the stream on the old one closes, and the hub
  // the client moved from is remembered so a move between two hubs (not the first
  // connection) can be told to the operator once the new one answered.
  let movedFrom: KnownHub | null = null;

  function switchTo(hub: KnownHub | null) {
    if (hub?.origin !== active?.origin) {
      closeStream();
      if (active !== null) {
        movedFrom = active;
      }
      active = hub;
    } else if (hub !== null && (hub.role !== active?.role || hub.name !== active?.name)) {
      // The same hub, better known (P5-01): before the login the list holds this origin with no
      // role; after it the hub has announced itself. The stream stays as it is.
      active = hub;
    }
  }

  // The list is read before the round, and a round's own login is what fills it in: the active
  // hub takes its row as the list has it once the round has ended.
  function refreshActive() {
    const row = deps.hubs().find((h) => h.origin === active?.origin);
    if (row !== undefined) {
      switchTo(row);
    }
  }

  async function attemptOnce(): Promise<void> {
    const list = deps.hubs();
    if (list.length === 0) {
      phase = "unreachable";
      return;
    }
    // Start from the active hub when it is still in the list, else from the top.
    let hub: KnownHub | null = list.find((h) => h.origin === active?.origin) ?? list[0] ?? null;
    while (hub !== null && started) {
      switchTo(hub);
      const outcome = await round(hub);
      if (!started) {
        return;
      }
      if (outcome === "ok") {
        refreshActive();
        failures.delete(hub.origin);
        down.delete(hub.origin);
        attempt = 0;
        clearRetry();
        if (movedFrom !== null && movedFrom.origin !== hub.origin) {
          deps.onNotice?.({ kind: "switchedHub", hub });
        }
        movedFrom = null;
        return;
      }
      if (outcome === "login") {
        phase = "loggedOut";
        clearRetry();
        return;
      }
      if (outcome === "setup") {
        phase = "setup";
        clearRetry();
        return;
      }
      if (outcome === "error") {
        // The hub answered and refused: not a failure, nothing to fail over from.
        phase = lastSyncedAt === null ? "unreachable" : "stale";
        scheduleRetry();
        return;
      }
      const record = recordFailure(failures.get(hub.origin) ?? [], deps.now());
      failures.set(hub.origin, record);
      if (down.has(hub.origin)) {
        // A hub declared unreachable stays so until it answers (a probe, a round): one more
        // silence moves the client on at once, so a dead list is walked whole each time.
        log(`${hub.origin}: still no answer`);
        hub = nextHub(list, hub.origin);
        continue;
      }
      if (!isUnreachable(record, deps.now())) {
        // Retry this hub soon; the rule needs three failures within the window.
        log(`${hub.origin}: no answer (${record.length} of 3 within 30 s)`);
        phase = lastSyncedAt === null ? "unreachable" : "stale";
        scheduleRetry();
        return;
      }
      log(`${hub.origin}: unreachable (${record.length} failures within 30 s)`);
      down.add(hub.origin);
      hub = nextHub(list, hub.origin);
    }
    if (!started) {
      return;
    }
    // Every hub in the list is unreachable.
    switchTo(null);
    phase = "unreachable";
    scheduleRetry();
  }

  async function attempts(): Promise<void> {
    do {
      wanted = false;
      await attemptOnce();
    } while (wanted && started);
  }

  // One loop at a time: a caller that finds one under way asks it for one more attempt and
  // waits for the loop, so `await syncNow()` always means "a round that started after I asked
  // has ended".
  async function syncNow(): Promise<void> {
    if (!started) {
      return;
    }
    if (loop !== null) {
      wanted = true;
      await loop;
      return;
    }
    const mine = attempts();
    loop = mine;
    try {
      await mine;
    } finally {
      loop = null;
    }
  }

  async function flush(): Promise<void> {
    if (!started) {
      return;
    }
    if (writes !== pushedWrites) {
      if (writeTimer !== null) {
        clearTimeout(writeTimer);
        writeTimer = null;
      }
      await syncNow();
      return;
    }
    // Nothing unread by a push; a round under way may still be sending what it read.
    if (loop !== null) {
      await loop;
    }
  }

  async function retry(id: string): Promise<void> {
    await restoreRefused();
    if (id === "") {
      return;
    }
    const key = ["entry", "incident", "register"]
      .map((kind) => `${kind}:${id}`)
      .find((candidate) => refused.has(candidate));
    if (key === undefined) {
      return;
    }
    retries.add(key);
    await syncNow();
  }

  // While on a fallback hub: the higher hubs, every 30 s; the first that answers is returned to.
  async function probe(): Promise<void> {
    const current = active;
    if (current === null || loop !== null) {
      return;
    }
    const better = higherHubs(deps.hubs(), current.origin);
    for (const hub of better) {
      try {
        await deps.client(hub.origin).get("/healthz");
      } catch {
        continue;
      }
      log(`${hub.origin} answers again; returning to it`);
      failures.delete(hub.origin);
      down.delete(hub.origin);
      switchTo(hub);
      await syncNow();
      return;
    }
  }

  function start() {
    if (started) {
      return;
    }
    started = true;
    probeTimer = setInterval(() => void probe(), PROBE_INTERVAL_MS);
    void restoreRefused().catch((error: unknown) => {
      log(`refused list: not read: ${error instanceof Error ? error.message : String(error)}`);
    });
    void syncNow();
  }

  function stop() {
    started = false;
    closeStream();
    clearRetry();
    if (probeTimer !== null) {
      clearInterval(probeTimer);
      probeTimer = null;
    }
    if (writeTimer !== null) {
      clearTimeout(writeTimer);
      writeTimer = null;
    }
    ready = null;
    phase = "idle";
  }

  // The write's own objects into the ready push, in this turn (P5-29): when the ready push holds
  // everything up to the write before this one — or the hub held everything then — the push
  // with this write is that plus these objects, and no database read stands between the write
  // and a page that goes in the next frame (WebKit's reads outlast a frame). Otherwise the read
  // below makes it ready.
  function addToReady(change: LocalWrite | undefined) {
    const written = change?.written ?? [];
    const base = pushBase;
    const device = deps.deviceId();
    if (written.length === 0 || base === null || device === "") {
      return;
    }
    let from: ReadyPush;
    if (ready !== null && ready.writes === writes - 1 && ready.origin === base.origin) {
      from = ready;
    } else if (pushedWrites === writes - 1 && preparing === null && loop === null) {
      from = {
        origin: base.origin,
        writes: pushedWrites,
        envelope: envelopeOf(device, { entries: [], incidents: [], register: [] }),
      };
    } else {
      return;
    }
    const entries = [...from.envelope.entries];
    let incidents = [...from.envelope.incidents];
    let register = [...from.envelope.register];
    for (const object of written) {
      if (change?.kind === "entry") {
        const entry = object as JournalEntry;
        if (!entries.some((held) => held.id === entry.id)) {
          entries.push(entry);
        }
      } else if (change?.kind === "incident") {
        const incident = object as Incident;
        incidents = [...incidents.filter((held) => held.id !== incident.id), incident];
      } else {
        const contact = object as RegisterEntry;
        register = [...register.filter((held) => held.id !== contact.id), contact];
      }
    }
    ready = {
      origin: from.origin,
      writes,
      envelope: { ...from.envelope, entries, incidents, register },
    };
  }

  function localWrite(change?: LocalWrite) {
    writes += 1;
    bump({ pendingPush: stats.pendingPush + 1 });
    // Made ready at once (P5-29), for a page that is hidden before the timer below runs: the
    // written objects now, and the whole push from the database after.
    addToReady(change);
    void prepare();
    if (writeTimer !== null) {
      return;
    }
    writeTimer = setTimeout(() => {
      writeTimer = null;
      void syncNow();
    }, LOCAL_WRITE_DELAY_MS);
  }

  // P5-29 (docs/open-questions.md 4.45): a write made in the last 300 ms before the page went
  // stayed on the device until the browser was opened again. Everything here is synchronous up
  // to the request: the push was made ready after the write, and the hub client calls fetch
  // before its first await.
  function pageHidden() {
    if (!started || writes === pushedWrites) {
      return;
    }
    const push = ready;
    if (push !== null && push === sentHidden) {
      // `pagehide` after `visibilitychange`: sent already.
      return;
    }
    if (push === null || push.writes <= pushedWrites) {
      log("page hidden: no push ready; the next round sends what waits");
      return;
    }
    // A round under way may be pushing the same: the hub takes a second copy as known.
    if (
      active?.origin !== push.origin ||
      (phase !== "live" && phase !== "stale" && phase !== "syncing")
    ) {
      log(`page hidden: ${push.origin} is not the hub in use; the next round sends what waits`);
      return;
    }
    if (writeTimer !== null) {
      clearTimeout(writeTimer);
      writeTimer = null;
    }
    const bytes = new TextEncoder().encode(JSON.stringify(push.envelope)).length;
    const keepalive = bytes <= KEEPALIVE_BODY_LIMIT;
    const count =
      push.envelope.entries.length + push.envelope.incidents.length + push.envelope.register.length;
    log(
      `page hidden: pushing ${count} objects (${bytes} bytes) ${keepalive ? "with keepalive" : "without keepalive: over the limit"}`,
    );
    sentHidden = push;
    const request = deps.client(push.origin).post("/sync/entries", push.envelope, { keepalive });
    // A page that stays (a tab put in the background) settles the rest in a round: the stamps,
    // the refused list, the counters.
    void request
      .catch((error: unknown) => {
        log(`page hidden: push failed: ${error instanceof Error ? error.message : String(error)}`);
      })
      .finally(() => {
        if (sentHidden === push) {
          sentHidden = null;
        }
        void syncNow();
      });
  }

  function changedElsewhere() {
    revision += 1;
  }

  function freshness(nowMs: number): SyncPhase {
    if (phase === "live" && lastHeardAt !== null && nowMs - lastHeardAt > STALE_AFTER_MS) {
      return "stale";
    }
    return phase;
  }

  return {
    phase: () => phase,
    activeHub: () => active,
    lastSyncedAt: () => lastSyncedAt,
    lastHeardAt: () => lastHeardAt,
    nextAttemptAt: () => nextAttemptAt,
    attempt: () => attempt,
    stats: () => stats,
    revision: () => revision,
    freshness,
    start,
    stop,
    syncNow,
    localWrite,
    pageHidden,
    changedElsewhere,
    flush,
    devices: () => deviceRows,
    rejections: () => rejections,
    retry,
    activeClient: () =>
      active === null || phase === "unreachable" || phase === "idle"
        ? null
        : deps.client(active.origin),
  };
}
