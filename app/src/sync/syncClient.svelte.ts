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
// A factory over injected clients, an EventSource factory and a clock, so the tests run against
// hubs in memory with fake timers; sync/index.ts builds the app's.

import type { JournalStore } from "../store/journalStore.ts";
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
  PROBE_INTERVAL_MS,
  recordFailure,
  STALE_AFTER_MS,
  type KnownHub,
} from "./hubs.ts";
import type { RadioState } from "./radioTypes.ts";
import { laterOf, loadWatermarks, saveWatermarks, type HubWatermarks } from "./watermarks.ts";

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
  pendingPush: number;
  rejected: number;
  // Register entries whose local version lost to the hub's in the last round (a toast).
  replaced: number;
}

export type SyncNotice =
  | { kind: "registerReplaced"; count: number }
  | { kind: "rejected"; count: number; reasons: string[] }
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
  openStream: (url: string) => StreamLike;
  now: () => number;
  onRadio: (hub: KnownHub, state: RadioState) => void;
  // The portal's events (P4-10): the `box` status, a `device` as it now reads, a `peer` row.
  onBox?: (hub: KnownHub, status: unknown) => void;
  onDevice?: (hub: KnownHub, device: unknown) => void;
  onPeer?: (hub: KnownHub, peer: unknown) => void;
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
  // A local write: the push runs shortly (coalesced).
  localWrite(): void;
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
  rejected: { id: string; kind: string; reason: string }[];
}

type RoundOutcome = "ok" | "login" | "unreachable" | "setup" | "error";

export const LOCAL_WRITE_DELAY_MS = 300;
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

  const failures = new Map<string, number[]>();
  // The hubs declared unreachable and not heard from since.
  const down = new Set<string>();
  let started = false;
  let running = false;
  let wanted = false;
  let retryTimer: ReturnType<typeof setTimeout> | null = null;
  let writeTimer: ReturnType<typeof setTimeout> | null = null;
  let probeTimer: ReturnType<typeof setInterval> | null = null;
  let stream: StreamLike | null = null;
  let streamHub: KnownHub | null = null;
  let watchdog: ReturnType<typeof setTimeout> | null = null;
  let streamWatermarks: HubWatermarks | null = null;

  const log = (line: string) => deps.log?.(`sync: ${line}`);

  function bump(patch: Partial<SyncStats>) {
    stats = { ...stats, ...patch };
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
    lastHeardAt = deps.now();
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
            if (result.replaced !== null) {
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
          }
          deps.onDevice?.(hub, data);
          break;
        case "peer":
          deps.onPeer?.(hub, data);
          break;
        case "reset":
          log("stream: reset; a full round before the stream is trusted");
          closeStream();
          void syncNow();
          return;
        case "heartbeat":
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
      const marks = await loadWatermarks(store, hub.origin);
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
            if (result.replaced !== null) {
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
      // Kept in the store's meta in the export's shape; nothing on a screen reads them.
      if (summary.devicesUpdatedAt !== null && summary.devicesUpdatedAt !== marks.devicesSince) {
        marks.devicesSince = await pullMutable<Device>(
          client,
          "/sync/devices",
          "devices",
          marks.devicesSince,
          async (device) => {
            await store.mergeDevices([exportDevice(device)]);
            return false;
          },
        );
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
      const entries = mine === "" ? [] : await store.entriesOfDeviceAbove(mine, hubHas);
      const incidents = await store.incidentsUpdatedAfter(marks.pushedSince);
      const register = await store.registerUpdatedAfter(marks.pushedSince);
      let pushed = 0;
      let rejected = 0;
      if (entries.length + incidents.length + register.length > 0 && mine !== "") {
        const envelope: Envelope = {
          format: "bcentral-journal",
          version: 1,
          deviceId: mine,
          exportedAt: new Date(deps.now()).toISOString(),
          incidents,
          register,
          entries,
        };
        const result = (await client.post("/sync/entries", envelope)) as PushResult;
        pushed = result.accepted;
        rejected = result.rejected.length;
        if (rejected > 0) {
          deps.onNotice?.({
            kind: "rejected",
            count: rejected,
            reasons: [...new Set(result.rejected.map((r) => r.reason))],
          });
        }
        let newest = marks.pushedSince;
        for (const item of [...incidents, ...register]) {
          newest = laterOf(newest, item.updatedAt);
        }
        marks.pushedSince = newest;
        // A rejected entry stays local and is offered again next round: the hub's summary,
        // not a watermark here, says what it holds of this device.
      }
      await saveWatermarks(store, hub.origin, marks);

      bump({
        pulled: stats.pulled + pulled,
        pushed: stats.pushed + pushed,
        pendingPush: rejected,
        rejected: stats.rejected + rejected,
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

  async function syncNow(): Promise<void> {
    if (!started) {
      return;
    }
    if (running) {
      wanted = true;
      return;
    }
    running = true;
    try {
      do {
        wanted = false;
        await attemptOnce();
      } while (wanted && started);
    } finally {
      running = false;
    }
  }

  // While on a fallback hub: the higher hubs, every 30 s; the first that answers is returned to.
  async function probe(): Promise<void> {
    const current = active;
    if (current === null || running) {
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
    phase = "idle";
  }

  function localWrite() {
    bump({ pendingPush: stats.pendingPush + 1 });
    if (writeTimer !== null) {
      return;
    }
    writeTimer = setTimeout(() => {
      writeTimer = null;
      void syncNow();
    }, LOCAL_WRITE_DELAY_MS);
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
    activeClient: () =>
      active === null || phase === "unreachable" || phase === "idle"
        ? null
        : deps.client(active.origin),
  };
}
