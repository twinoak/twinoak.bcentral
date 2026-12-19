// The box as this app sees it (P4-10; contract/sync-api.openapi.yaml "box", "admin", "peers";
// sync-protocol.md "Box lifecycle"): the hub's BoxStatus — read from `/box/status`, kept live
// by the `box` event in operational mode and by polling in setup mode, where there is no
// stream — and the portal's actions: the desired configuration (GET / PUT `/box/config`), the
// apply (`POST /box/apply`, the agent's per-item result), reboot, factory reset, the device
// list with revocation and the password changes (`/admin/*`), the peers (`/peers`, pairing,
// sync now), the hub's identity and versions. Every refusal keeps the contract's code
// (`BoxActionError`), so a screen turns it into one sentence (box.error.<code>).
//
// A factory over an injected client and clock, like sync/radio.svelte.ts; sync/index.ts builds
// the app's. The client is the one for the hub the portal talks to: in setup mode the own
// origin (the only hub there is), in operational mode the active hub when it is a box.

import {
  HubMovedError,
  HubRequestError,
  HubUnreachableError,
  type FetchLike,
  type HubClient,
} from "./hubClient.ts";
import type {
  ApplyResult,
  BoxBackups,
  BoxConfig,
  BoxStatus,
  BoxUpdates,
  CertBlock,
  Device,
  HubIdentity,
  HubVersion,
  JournalVerification,
  PairPreview,
  Peer,
  Presence,
  TakeoverOffer,
} from "./boxTypes.ts";

// How often the status is read when no stream carries it (setup mode); the agent writes it
// every 10 s and the hub reads the file every 2 s (P4-09).
export const STATUS_POLL_MS = 3_000;

export class BoxActionError extends Error {
  readonly code: string;
  readonly status: number | null;
  readonly details: Record<string, unknown>;
  constructor(
    code: string,
    message: string,
    status: number | null = null,
    details: Record<string, unknown> = {},
  ) {
    super(message);
    this.name = "BoxActionError";
    this.code = code;
    this.status = status;
    this.details = details;
  }
}

export interface BoxPortalDeps {
  // The client of the hub the portal talks to, or null while there is none.
  client: () => HubClient | null;
  now: () => number;
  // For the "test internet" probe of another hub's /healthz (CORS allows a paired hub);
  // the browser's fetch unless a test injects one.
  fetch?: FetchLike;
  log?: (line: string) => void;
}

export interface BoxPortal {
  // The last BoxStatus the hub gave, or null before one.
  status(): BoxStatus | null;
  // When `status()` was read or received (ms), or null.
  statusAt(): number | null;
  // Bumped on every status; the screens re-derive on it.
  revision(): number;
  // Bumped on every `device` and `peer` event, so the portal's lists reload.
  listRevision(): number;
  noteListChange(): void;
  // The peer rows as last read — from the status, GET /peers, or a `peer` event (P4-12); null
  // before any of them. The sync chip's peer line reads the internet hub's row here.
  peers(): Peer[] | null;
  // A `peer` event from the stream: the row replaces the one with its id, or is added.
  applyPeer(peer: Peer): void;
  // GET /box/status; null when the hub is not a box (501) or cannot be asked.
  refreshStatus(): Promise<BoxStatus | null>;
  // GET /box/presence (P4-18): the window without a session, on a box in setup mode; null when
  // the hub answers 404 (any other state) or cannot be asked.
  presence(): Promise<Presence | null>;
  // Whether the box has left setup mode (P5-03), asked without a session: GET /box/presence is
  // 404 in every other state, and a box in operational mode redirects the plain-HTTP address to
  // its HTTPS name (P5-35). Null when the box cannot be asked.
  leftSetup(): Promise<boolean | null>;
  // The setup wizard has seen the box leave setup mode (P5-20): the top bar stops saying "in
  // setup" — this page's hub no longer answers as one, and no round will say so.
  switched(): boolean;
  noteSwitched(): void;
  // POST /box/certificate/renew (P4-18): the agent starts `box-cert force`; the cert block as
  // it stands (the outcome lands in the status later).
  renewCertificate(): Promise<CertBlock>;
  // A `box` event from the stream.
  applyStatus(status: BoxStatus): void;
  // Polls /box/status while there is no stream (setup mode); returns the stop function.
  startPolling(intervalMs?: number): () => void;
  reset(): void;
  identity(): Promise<HubIdentity>;
  version(): Promise<HubVersion>;
  getConfig(): Promise<BoxConfig | null>;
  putConfig(config: BoxConfig): Promise<BoxConfig>;
  apply(): Promise<ApplyResult>;
  reboot(): Promise<void>;
  factoryReset(confirm: string): Promise<void>;
  listDevices(): Promise<Device[]>;
  revokeDevice(deviceId: string): Promise<Device>;
  changePassword(role: "staff" | "admin", newPassword: string): Promise<void>;
  listPeers(): Promise<Peer[]>;
  pair(url: string, code: string): Promise<Peer>;
  // POST /peers/pair/preview (P5-15): what a pairing with that hub would do to the box's
  // association id; nothing changes.
  previewPairing(url: string): Promise<PairPreview>;
  syncPeerNow(peerId: string): Promise<Peer>;
  // GET <origin>/healthz on another hub (the "test internet" button): true when it answers.
  probe(origin: string): Promise<boolean>;
  // POST /box/verify-journal (P4-16): every entry's signature checked on the box, now. The box
  // keeps the report (P5-10).
  verifyJournal(): Promise<JournalVerification>;
  // GET /box/verify-journal (P5-10): the report the box kept from its last check, with its
  // time; null when it has run none since it started.
  lastVerification(): Promise<JournalVerification | null>;
  // GET /box/updates (P5-11): the releases the box could install and what it runs; null before
  // the box has published a list (404).
  updates(): Promise<BoxUpdates | null>;
  // POST /box/updates/check: the box reads its releases again, now.
  checkUpdates(): Promise<void>;
  // POST /box/updates/install: the box downloads, verifies and writes the release and reboots
  // into it. `confirmOpenOperation` is the typed sentence, asked for while an operation is open.
  installUpdate(tag: string, confirmOpenOperation: string | null): Promise<void>;
  // GET /box/backups (P5-12): the stick in the port, this box's copies on it, the last outcome;
  // null before the agent has published its first look (404).
  backups(): Promise<BoxBackups | null>;
  // POST /box/backups/now: a copy now; the outcome lands in the status.
  backUpNow(): Promise<void>;
  // POST /box/backups/stick: adopt the stick in the port, or forget the one the box uses.
  setBackupStick(action: "use" | "forget"): Promise<BoxBackups>;
  // GET /box/backups/takeover (setup mode, the button pressed, no session): the copies on the
  // stick and the box's one-time recipient. Null when the box does not offer one (404, 403).
  takeoverOffer(): Promise<TakeoverOffer | null>;
  // POST /box/backups/takeover: `encryptedKey` is the backup key, encrypted in this browser to
  // the offer's recipient (lib/backupKey.ts), base64. A refusal names the file (BoxActionError).
  takeOver(copy: string, boxName: string, encryptedKey: string): Promise<void>;
}

export function isPresence(value: unknown): value is Presence {
  return (
    typeof value === "object" &&
    value !== null &&
    typeof (value as Presence).open === "boolean" &&
    "until" in value
  );
}

export function isBoxStatus(value: unknown): value is BoxStatus {
  return (
    typeof value === "object" &&
    value !== null &&
    typeof (value as BoxStatus).mode === "string" &&
    typeof (value as BoxStatus).presence === "object"
  );
}

export function isPeer(value: unknown): value is Peer {
  return (
    typeof value === "object" &&
    value !== null &&
    typeof (value as Peer).id === "string" &&
    typeof (value as Peer).url === "string" &&
    typeof (value as Peer).role === "string" &&
    typeof (value as Peer).syncing === "boolean"
  );
}

// The one error path of every call: a refusal keeps its code, a hub that is away is `offline`,
// an origin that redirects elsewhere is `moved` (P5-35: a box that has switched to operational
// mode, seen from the setup portal's plain-HTTP tab).
export function translateBoxError(error: unknown): BoxActionError {
  if (error instanceof BoxActionError) {
    return error;
  }
  if (error instanceof HubMovedError) {
    return new BoxActionError("moved", error.message);
  }
  if (error instanceof HubRequestError) {
    return new BoxActionError(error.code, error.message, error.status, error.details);
  }
  if (error instanceof HubUnreachableError) {
    return new BoxActionError("offline", error.message);
  }
  return new BoxActionError("other", error instanceof Error ? error.message : String(error));
}

export function createBoxPortal(deps: BoxPortalDeps): BoxPortal {
  let status: BoxStatus | null = $state.raw(null);
  let statusAt: number | null = $state(null);
  let revision = $state(0);
  let listRevision = $state(0);
  let peers: Peer[] | null = $state.raw(null);
  let switched = $state(false);

  function set(next: BoxStatus) {
    status = next;
    statusAt = deps.now();
    revision += 1;
    if (next.peers !== undefined) {
      peers = next.peers;
    }
  }

  function applyPeer(peer: Peer) {
    const rest = (peers ?? []).filter((row) => row.id !== peer.id);
    peers = [...rest, peer].sort((a, b) => a.pairedAt.localeCompare(b.pairedAt));
    listRevision += 1;
  }

  function require(): HubClient {
    const client = deps.client();
    if (client === null) {
      throw new BoxActionError("offline", "no hub is reachable");
    }
    return client;
  }

  async function call<T>(action: (client: HubClient) => Promise<unknown>): Promise<T> {
    try {
      return (await action(require())) as T;
    } catch (error) {
      throw translateBoxError(error);
    }
  }

  async function refreshStatus(): Promise<BoxStatus | null> {
    const client = deps.client();
    if (client === null) {
      return null;
    }
    try {
      // A redirect is never followed (P5-35): the box's 308 to its HTTPS name is another origin.
      const answer = await client.get("/box/status", { redirect: "manual" });
      if (isBoxStatus(answer)) {
        set(answer);
        return answer;
      }
      return null;
    } catch (error) {
      deps.log?.(`box: status not read: ${translateBoxError(error).code}`);
      return null;
    }
  }

  async function presence(): Promise<Presence | null> {
    const client = deps.client();
    if (client === null) {
      return null;
    }
    try {
      const answer = await client.get("/box/presence", { redirect: "manual" });
      return isPresence(answer) ? answer : null;
    } catch (error) {
      const translated = translateBoxError(error);
      if (translated.status !== 404) {
        deps.log?.(`box: presence not read: ${translated.code}`);
      }
      return null;
    }
  }

  async function leftSetup(): Promise<boolean | null> {
    try {
      await require().get("/box/presence", { redirect: "manual" });
      return false;
    } catch (error) {
      // 404: a hub that is in another mode; `moved`: the box's 308 to its HTTPS name (P5-35).
      const translated = translateBoxError(error);
      return translated.status === 404 || translated.code === "moved" ? true : null;
    }
  }

  function startPolling(intervalMs = STATUS_POLL_MS): () => void {
    let stopped = false;
    const timer = setInterval(() => {
      if (!stopped) {
        void refreshStatus();
      }
    }, intervalMs);
    void refreshStatus();
    return () => {
      stopped = true;
      clearInterval(timer);
    };
  }

  async function getConfig(): Promise<BoxConfig | null> {
    try {
      return (await require().get("/box/config")) as BoxConfig;
    } catch (error) {
      const translated = translateBoxError(error);
      if (translated.status === 404) {
        // Nothing saved yet (a fresh box; P4-09's follow-up names the 404).
        return null;
      }
      throw translated;
    }
  }

  async function lastVerification(): Promise<JournalVerification | null> {
    try {
      return (await require().get("/box/verify-journal")) as JournalVerification;
    } catch (error) {
      const translated = translateBoxError(error);
      if (translated.status === 404) {
        // No check has run since the hub started.
        return null;
      }
      throw translated;
    }
  }

  async function updates(): Promise<BoxUpdates | null> {
    try {
      return (await require().get("/box/updates")) as BoxUpdates;
    } catch (error) {
      const translated = translateBoxError(error);
      if (translated.status === 404) {
        // The box has published no list yet.
        return null;
      }
      throw translated;
    }
  }

  async function backups(): Promise<BoxBackups | null> {
    try {
      return (await require().get("/box/backups")) as BoxBackups;
    } catch (error) {
      const translated = translateBoxError(error);
      if (translated.status === 404) {
        // The agent has not looked at the USB port yet.
        return null;
      }
      throw translated;
    }
  }

  async function takeoverOffer(): Promise<TakeoverOffer | null> {
    try {
      return (await require().get("/box/backups/takeover")) as TakeoverOffer;
    } catch (error) {
      const translated = translateBoxError(error);
      if (translated.status === 404 || translated.status === 403) {
        // Not a box in setup mode, or the button has not been pressed.
        return null;
      }
      throw translated;
    }
  }

  return {
    status: () => status,
    statusAt: () => statusAt,
    revision: () => revision,
    listRevision: () => listRevision,
    noteListChange: () => {
      listRevision += 1;
    },
    peers: () => peers,
    applyPeer,
    refreshStatus,
    presence,
    leftSetup,
    switched: () => switched,
    noteSwitched: () => {
      switched = true;
    },
    renewCertificate: () => call<CertBlock>((client) => client.post("/box/certificate/renew")),
    applyStatus: set,
    startPolling,
    reset: () => {
      status = null;
      statusAt = null;
      peers = null;
      revision += 1;
    },
    identity: () => call<HubIdentity>((client) => client.get("/.well-known/bcentral-hub.json")),
    version: () => call<HubVersion>((client) => client.get("/version")),
    getConfig,
    putConfig: (config) => call<BoxConfig>((client) => client.put("/box/config", config)),
    apply: () => call<ApplyResult>((client) => client.post("/box/apply")),
    reboot: async () => {
      await call<null>((client) => client.post("/box/reboot"));
    },
    factoryReset: async (confirm) => {
      await call<null>((client) => client.post("/box/factory-reset", { confirm }));
    },
    listDevices: () => call<Device[]>((client) => client.get("/admin/devices")),
    revokeDevice: (deviceId) =>
      call<Device>((client) => client.delete(`/admin/devices/${deviceId}`)),
    changePassword: async (role, newPassword) => {
      await call<null>((client) => client.post("/admin/password", { role, newPassword }));
    },
    listPeers: async () => {
      const rows = await call<Peer[]>((client) => client.get("/peers"));
      peers = rows;
      return rows;
    },
    pair: (url, code) => call<Peer>((client) => client.post("/peers/pair", { url, code })),
    previewPairing: (url) =>
      call<PairPreview>((client) => client.post("/peers/pair/preview", { url })),
    syncPeerNow: (peerId) => call<Peer>((client) => client.post(`/peers/${peerId}/sync-now`)),
    verifyJournal: () => call<JournalVerification>((client) => client.post("/box/verify-journal")),
    lastVerification,
    updates,
    checkUpdates: async () => {
      await call<null>((client) => client.post("/box/updates/check"));
    },
    installUpdate: async (tag, confirmOpenOperation) => {
      await call<null>((client) =>
        client.post(
          "/box/updates/install",
          confirmOpenOperation === null ? { tag } : { tag, confirmOpenOperation },
        ),
      );
    },
    backups,
    backUpNow: async () => {
      await call<null>((client) => client.post("/box/backups/now"));
    },
    setBackupStick: (action) =>
      call<BoxBackups>((client) => client.post("/box/backups/stick", { action })),
    takeoverOffer,
    takeOver: async (copy, boxName, encryptedKey) => {
      await call<null>((client) =>
        client.post("/box/backups/takeover", { copy, boxName, encryptedKey }),
      );
    },
    probe: async (origin) => {
      try {
        const response = await (deps.fetch ?? fetch)(`${origin.replace(/\/+$/, "")}/healthz`, {
          method: "GET",
          credentials: "omit",
          signal: AbortSignal.timeout(10_000),
        });
        return response.ok;
      } catch {
        return false;
      }
    },
  };
}
