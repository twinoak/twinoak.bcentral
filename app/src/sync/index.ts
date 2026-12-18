// The app's hub-side services (P4-06): the auth state the login gate reads, the sync client,
// the hub's radio, and the actions the screens take on a radio message through the hub. The
// origin the app was loaded from is the primary hub (in `npm run dev` the dev server proxies
// the API to VITE_HUB_URL, so it is still the own origin); `/auth/me` announces the rest, the
// settings may add more below them (contract/sync-protocol.md, "Client failover").

import { markClockSynced } from "../lib/clock.svelte.ts";
import { showToast } from "../lib/toast.svelte.ts";
import { t } from "../i18n/index.svelte.ts";
import { isEnrolled, setEnrolled, settings } from "../lib/settings.svelte.ts";
import { readStorage, writeStorage } from "../lib/storage.ts";
import { journalStore } from "../store/index.ts";
import { handoffReason } from "../store/handoff.ts";
import { resendByHand as resendWithStore, type CourierHandoff } from "../store/handover.ts";
import type { JournalEntry, Transport } from "../store/types.ts";
import { createAuth } from "./auth.svelte.ts";
import {
  BoxActionError,
  createBoxPortal,
  isBoxStatus,
  isPeer,
  translateBoxError,
} from "./box.svelte.ts";
import { createClockSync } from "./clockSync.svelte.ts";
import { createHubClient, type HubClient } from "./hubClient.ts";
import {
  createHubReload,
  probeOrigin,
  refreshCachedDocument,
  watchPolicy,
} from "../lib/hubReload.svelte.ts";
import { hubList, normalizeOrigin } from "./hubs.ts";
import { createHubTime } from "./hubTime.svelte.ts";
import { createHubRadio, RadioActionError } from "./radio.svelte.ts";
import { linkTabs, TAB_CHANNEL } from "./otherTabs.ts";
import { createSyncClient, type StreamLike } from "./syncClient.svelte.ts";

const inBrowser = typeof window !== "undefined" && typeof document !== "undefined";
const HUBS_KEY = "bcentral.hubs";

// The primary hub: the origin the app was loaded from.
export const ownOrigin = inBrowser ? location.origin : "http://localhost";

const clients = new Map<string, HubClient>();

export function hubClient(origin: string): HubClient {
  let client = clients.get(origin);
  if (client === undefined) {
    client = createHubClient(origin, { fetch: (input, init) => fetch(input, init) });
    clients.set(origin, client);
  }
  return client;
}

export const auth = createAuth({
  origin: ownOrigin,
  client: hubClient,
  store: journalStore,
  deviceId: () => settings.deviceId,
  enrolledOn: () => settings.enrolledOn,
  deviceName: () => settings.deviceName,
  setEnrolled,
  now: () => Date.now(),
  readHubs: () => readStorage(HUBS_KEY),
  writeHubs: (json) => writeStorage(HUBS_KEY, json),
  // Let in by a card (P5-01) — a code, the admin password, a re-enrolment, the staff password:
  // a round now, on the client that waited at "not logged in". The one path for all four.
  onLoggedIn: () => void sync.syncNow(),
});

// The page's own Content-Security-Policy (P5-16, lib/hubReload.svelte.ts): it names the hubs
// that were paired when the hub served the document. A hub of the announced list that the
// browser refuses this page means the page must be loaded again before it can fail over to it:
// the board does so by itself, every other page shows a notice with a Reload button.
const RELOADED_FOR_KEY = "bcentral.reloadedFor";

function readReloadedFor(): string[] {
  try {
    const parsed: unknown = JSON.parse(readStorage(RELOADED_FOR_KEY) ?? "[]");
    return Array.isArray(parsed)
      ? parsed.filter((item): item is string => typeof item === "string")
      : [];
  } catch {
    return [];
  }
}

function announcedOrigins(): string[] {
  const origins: string[] = [];
  for (const link of auth.announcedHubs()) {
    const origin = normalizeOrigin(link.url);
    if (origin !== null && origin !== ownOrigin) {
      origins.push(origin);
    }
  }
  return origins;
}

export const hubReload = createHubReload({
  origins: announcedOrigins,
  probe: probeOrigin,
  readReloadedFor,
  writeReloadedFor: (origins) => writeStorage(RELOADED_FOR_KEY, JSON.stringify(origins)),
  refreshDocument: refreshCachedDocument,
  reloadPage: () => location.reload(),
});

export const hubRadio = createHubRadio({
  client: () => sync.activeClient(),
  // Logged out, the radio is not known (P5-16): never the last state seen.
  loggedOut: () => sync.phase() === "loggedOut",
  store: journalStore,
  // A radio action waits for the pending push (P5-01): the hub knows what the action names.
  flush: () => sync.flush(),
  operator: () => settings.operatorName.trim(),
  now: () => Date.now(),
  log: (line) => console.log(line),
});

// The box portal (P4-10): in setup mode the own origin is the only hub; in operational mode
// the active hub, when it is a box (the `/box/*` routes are 501 on the internet hub).
export const boxPortal = createBoxPortal({
  client: () => {
    if (auth.phase() === "setup") {
      return hubClient(ownOrigin);
    }
    const active = sync.activeHub();
    return active !== null && active.role === "box" ? sync.activeClient() : null;
  },
  now: () => Date.now(),
  log: (line) => console.log(line),
});

// The hub's time for the board's clock (P4-13): since P5-01 the offset comes off the stream's
// heartbeat (the sync client's onHeartbeat below), every 15 s on whichever hub the stream is on;
// nothing is fetched for it.
export const hubTime = createHubTime({
  fetch: (input, init) => fetch(input, init),
  now: () => Date.now(),
  log: (line) => console.log(line),
});

// The journal's clock keeps the contract's source (sync-protocol.md "Time"): the Date header of
// /auth/me, measured on an instance of its own so the two clocks never write each other's offset.
const journalHubTime = createHubTime({
  fetch: (input, init) => fetch(input, init),
  now: () => Date.now(),
  log: (line) => console.log(line),
});

// The journal's clock from the hub (P4-15): when the active hub's /auth/me says its clockTrust is
// ntp, this browser's entries are stamped ntp with the hub's time, nothing asked of the operator.
export const clockSync = createClockSync({
  hubTime: journalHubTime,
  me: (origin) => auth.me(origin),
  markSynced: markClockSynced,
  now: () => Date.now(),
  log: (line) => console.log(line),
});

// Whether the hub this app talks to is a box in operational mode: the two box chips and
// Settings → Box exist there and nowhere else.
export function onBox(): boolean {
  const active = sync.activeHub();
  return active !== null && active.role === "box" && auth.me(active.origin)?.mode === "operational";
}

// Whether this device holds the admin role on the hub it talks to (the portal's routes).
export function isAdmin(): boolean {
  const active = sync.activeHub();
  return active !== null && auth.me(active.origin)?.role === "admin";
}

function openStream(url: string): StreamLike {
  // The cookie goes with the stream, also to a paired hub's origin (CORS, the contract).
  return new EventSource(url, { withCredentials: true });
}

export const sync = createSyncClient({
  store: journalStore,
  deviceId: () => settings.deviceId,
  hubs: () => hubList(ownOrigin, auth.announcedHubs(), settings.additionalHubs),
  client: hubClient,
  ensureSession: auth.ensureSession,
  association: (origin) => auth.me(origin)?.associationId ?? null,
  // A `peer` event named a hub the list lacks (P5-16): /auth/me again, at once.
  refreshHubs: auth.refreshMe,
  openStream,
  now: () => Date.now(),
  onRadio: (hub, state) => {
    if (hub.origin === sync.activeHub()?.origin) {
      hubRadio.applyState(state);
    }
  },
  onBox: (hub, status) => {
    if (hub.origin === sync.activeHub()?.origin && isBoxStatus(status)) {
      boxPortal.applyStatus(status);
    }
  },
  onDevice: () => boxPortal.noteListChange(),
  // The board's clock (P5-01): the heartbeat of the stream, on whichever hub it is open.
  onHeartbeat: (hub, at, receivedAt) => {
    hubTime.heartbeat(hub.origin, at, receivedAt);
  },
  // A peer row as the box's round leaves it (P4-12): the sync chip's peer line follows it.
  onPeer: (hub, peer) => {
    if (hub.origin === sync.activeHub()?.origin && isPeer(peer)) {
      boxPortal.applyPeer(peer);
    } else {
      boxPortal.noteListChange();
    }
  },
  onNotice: (notice) => {
    if (notice.kind === "switchedHub") {
      showToast(t(notice.hub.role === "internet" ? "sync.switched.internet" : "sync.switched.box"));
      hubRadio.reset();
      void hubRadio.refresh();
    } else if (notice.kind === "registerReplaced") {
      showToast(t("sync.registerReplaced", { n: notice.count }));
    } else if (notice.kind === "associationChanged") {
      showToast(t("sync.associationChanged"));
    } else if (notice.kind === "rejected") {
      // Which ones and why is the list in the sync popover (P5-16), each reason as a sentence;
      // after the box joined another association the toast says why first (P5-25).
      const refused = t("sync.rejectedToast", { n: notice.count });
      showToast(
        notice.afterAssociationChange === true
          ? `${t("sync.associationChanged")} ${refused}`
          : refused,
      );
    }
  },
  log: (line) => console.log(line),
});

// The radio state follows the active hub: asked once a round lands on a hub — a new one, or the
// same one back after an outage — then kept by the `radio` events. While no hub answers the
// radio reads as offline by itself (sync/radio.svelte.ts availability).
let radioRefreshedOn: string | null = null;

function followHub(): void {
  // A hub the list has gained is asked about once (P5-16): may this page talk to it?
  hubReload.check();
  const active = sync.activeHub();
  const phase = sync.phase();
  if (active === null || (phase !== "live" && phase !== "stale")) {
    if (phase === "unreachable" || phase === "loggedOut") {
      if (phase === "loggedOut" && radioRefreshedOn !== null) {
        // Without a session the last radio state is nobody's to show (P5-16).
        hubRadio.reset();
      }
      radioRefreshedOn = null;
    }
    return;
  }
  if (radioRefreshedOn !== active.origin) {
    radioRefreshedOn = active.origin;
    void hubRadio.refresh();
    boxPortal.reset();
    if (active.role === "box") {
      void boxPortal.refreshStatus();
    }
  }
  void clockSync.follow(active.origin);
}

// The sentence for a refused or failed portal action: the contract's code as a key
// (box.error.<code>), with the pointer of an invalid field where there is one.
export function boxErrorText(error: unknown): string {
  const translated = error instanceof BoxActionError ? error : translateBoxError(error);
  const key = `box.error.${translated.code}`;
  const pointer = translated.details["pointer"];
  // association_mismatch names the two ids (P5-15).
  const ours = translated.details["ours"];
  const theirs = translated.details["theirs"];
  const params = {
    pointer: typeof pointer === "string" ? pointer : "",
    error: translated.message,
    ours: typeof ours === "string" ? ours : "",
    theirs: typeof theirs === "string" ? theirs : "",
  };
  const known = t(key, params);
  if (known !== key) {
    return known;
  }
  return t("box.error.other", params);
}

// The courier copy of a given-up radio message (P3-01, P3-07; the reason on the original is the
// hub's to write since P4-06): the copy and its point are this device's records and are written
// first; then the hub is asked to record the reason as a give-up. With no hub the copy stands
// and the reason is not written — the toast says so, and the message stays among the undelivered.
export interface CourierResult extends CourierHandoff {
  givenUp: JournalEntry | null;
  // Why the hub did not write the reason, or null.
  hubError: string | null;
}

export async function resendByHand(
  original: JournalEntry,
  input: { transport: Transport; body: string; pointId?: string | null },
): Promise<CourierResult> {
  const store = await journalStore();
  const handoff = await resendWithStore(store, original, {
    operator: settings.operatorName.trim(),
    transport: input.transport,
    body: input.body,
    pointId: input.pointId,
  });
  // The fixed words the lists read back (store/handoff.ts); the radio was refused above.
  const reason = handoffReason(input.transport) ?? "";
  try {
    const givenUp = await hubRadio.giveUp(original.id, reason);
    return { ...handoff, givenUp, hubError: null };
  } catch (error) {
    const code = error instanceof RadioActionError ? error.code : "other";
    return { ...handoff, givenUp: null, hubError: radioErrorText(error, code) };
  }
}

// The sentence for a refused or failed radio action: the contract's code as a key, with its
// details where they matter (text_too_long, no_radio_here).
export function radioErrorText(
  error: unknown,
  code = error instanceof RadioActionError ? error.code : "other",
): string {
  const details = error instanceof RadioActionError ? error.details : {};
  const key = `radio.error.${code}`;
  const known = t(key, {
    n: typeof details["bytes"] === "number" ? details["bytes"] : 0,
    max: typeof details["max"] === "number" ? details["max"] : 160,
    // incident_not_found (P5-01): the operation the box does not hold, by name.
    name: typeof details["incidentName"] === "string" ? details["incidentName"] : "",
  });
  if (known !== key) {
    return known;
  }
  return t("radio.error.other", { error: error instanceof Error ? error.message : String(error) });
}

// Starts everything, once the page is there: the login, then the sync; a local write pushes;
// the browser's online event and a wake retry at once.
export function startSync(): void {
  if (!inBrowser) {
    return;
  }
  void journalStore().then((store) => {
    store.onChange((change) => {
      if (!change.remote && isEnrolled()) {
        sync.localWrite(change);
      }
    });
    // What another tab of this browser stored, this tab's screens read too (P5-29, otherTabs.ts).
    if (typeof BroadcastChannel !== "undefined") {
      linkTabs({
        onChange: (listener) => store.onChange(listener),
        channel: new BroadcastChannel(TAB_CHANNEL),
        changedElsewhere: () => sync.changedElsewhere(),
      });
    }
  });
  void auth.start().then(() => {
    sync.start();
  });
  // What the browser's policy refuses this page (P5-16), from the first probe on.
  watchPolicy(hubReload.refused);
  hubReload.check();
  window.addEventListener("online", () => void sync.syncNow());
  // Hidden (P5-29): what waits to be pushed leaves now, with keepalive, not after the 300 ms — the
  // lid may be shutting. `pagehide` too: a page that is left is not always hidden first.
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible") {
      void sync.syncNow();
    } else {
      sync.pageHidden();
    }
  });
  window.addEventListener("pagehide", () => sync.pageHidden());
  setInterval(followHub, 1000);
}
