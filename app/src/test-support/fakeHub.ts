// Hubs in memory for the sync tests (P4-06): each FakeHub speaks the contract's routes the
// client uses — /auth/me, /auth/challenge, /auth/login (the signature verified against the
// enrolled JWK with WebCrypto), /auth/enroll, /auth/invitations, /healthz, /sync/summary,
// /sync/since, /sync/register, /sync/incidents, /sync/entries, /radio/state — over a fetch
// that dispatches by origin and carries a cookie jar per origin like a browser. A hub can be
// made unreachable (every request fails like a network error), can publish events to the fake
// EventSources open on it, and two hubs can run a mocked peer sync (the union of what they
// hold, both ways).

// Real time, for the silent agent's wait (P5-28): the test moves the hub's clock meanwhile.
import { setTimeout as agentPoll } from "node:timers/promises";
import { canonicalJson } from "../lib/canonical.ts";
import { entrySigningMessage } from "../lib/entrySignature.ts";
import type { Envelope, Incident, JournalEntry, RegisterEntry } from "../store/types.ts";
import type { JournalVerification, VerificationFailure } from "../sync/boxTypes.ts";
import type { FetchLike } from "../sync/hubClient.ts";
import type { HubLink, HubRole } from "../sync/hubs.ts";
import type { RadioState } from "../sync/radioTypes.ts";
import type { StreamLike } from "../sync/syncClient.svelte.ts";

export interface FakeDevice {
  deviceId: string;
  publicKey: JsonWebKey;
  // The keys a re-enrolment replaced (P4-16): old entries verify against them. Each carries
  // `validUntil` (P5-10): a client's push signed with it is key_rotated after that.
  previousKeys?: (JsonWebKey & { validUntil: string })[];
  role: "staff" | "admin";
  revoked: boolean;
  enrolledBy?: "invitation" | "setup" | "admin" | "pairing";
  updatedAt?: string;
}

const DEVICE_UPDATED_AT = "2026-12-05T10:00:00Z";

// A previous key takes new entries for seven days after the rotation (P5-10).
export const PREVIOUS_KEY_LIFETIME_MS = 7 * 24 * 60 * 60_000;

// A code; `forDeviceId` when it was minted for a device that is to keep its id (P5-10).
interface FakeInvitation {
  expiresAt: string;
  used: boolean;
  forDeviceId?: string;
}

interface Request {
  method: string;
  path: string;
  body: unknown;
}

export interface FakeHubOptions {
  origin: string;
  role: HubRole;
  name: string;
  hubId: string;
  hasRadio?: boolean;
  // The hub's own clock trust as /auth/me announces it (P4-15); unknown unless a test says ntp.
  clockTrust?: "ntp" | "unknown";
  staffPassword?: string;
  adminPassword?: string;
  setupPassword?: string;
  mode?: "setup" | "operational";
  domain?: string;
  // The association the hub serves (P5-15): DEFAULT_ASSOCIATION unless a test gives the hub
  // its own, as a hub that minted its id at its first start has.
  associationId?: string;
}

export const DEFAULT_ASSOCIATION = "01JEJ00000000000000000GVF1";

// The shape of a password hash, of no password: built here so the tree holds no hash literal.
const FAKE_HASH = ["pbkdf2-sha256", "1", btoa("not-real"), btoa("not-real")].join("$");

export const STAFF_PASSWORD = "stab-kaffe-lygte-9-nord";
export const ADMIN_PASSWORD = "admin-regn-kort-4-vest";
export const SETUP_PASSWORD = "bcentral-setup";

// What the fake agent answers to an apply (P4-10): applied for every item, or what a test sets.
export type FakeApplyOutcome = "applied" | "unchanged" | "failed";
const APPLY_ITEMS = [
  "association",
  "wifi",
  "uplink",
  "passwords",
  "certificate",
  "timezone",
  "ssh",
  "mode",
];

export class FakeHub {
  readonly origin: string;
  readonly role: HubRole;
  readonly name: string;
  readonly hubId: string;
  // Not readonly: a box that holds no journal takes its peer's id at pairing (P5-15).
  associationId: string;
  // The association's own data as this hub holds it, and every version a peer pushed with
  // POST /sync/association (the box does right after pairing).
  associationData: Record<string, unknown>;
  readonly associationPushes: Record<string, unknown>[] = [];
  hasRadio: boolean;
  clockTrust: "ntp" | "unknown";
  reachable = true;
  mode: "setup" | "operational" = "operational";
  readonly staffPassword: string;
  readonly adminPassword: string;
  readonly setupPassword: string;
  readonly domain: string;
  // The box portal (P4-10): the agent's status.json as the test writes it, the saved
  // configuration, the pending password hashes, the apply outcome, the setup sessions, the
  // peers, the flags the admin wrote.
  boxStatus: Record<string, unknown> | null = null;
  boxConfig: Record<string, unknown> | null = null;
  pendingPasswords: { staff?: string; admin?: string } = {};
  applyOutcome: FakeApplyOutcome = "applied";
  applyCalls = 0;
  // The last apply as the status reports it (`lastApply`, P5-35): the hub's answer, kept.
  lastApply: Record<string, unknown> | null = null;
  // Requests this hub handles whose answer never reaches the browser ("POST /box/apply", P5-35:
  // the box's wifi restarts under the tab during the apply).
  readonly loseAnswers = new Set<string>();
  // A box in operational mode on its plain-HTTP address (P5-35): every request is answered with
  // a redirect to this origin (box/caddy/Caddyfile.operational's 308); null: none.
  redirectTo: string | null = null;
  readonly setupSessions = new Set<string>();
  readonly peerRows: Record<string, unknown>[] = [];
  // The internet hub a pairing reaches, by url; null answers 502.
  pairTarget: FakeHub | null = null;
  readonly pairingCodes = new Set<string>();
  // The box name a pairing code was minted for (`bcentral box add <short>`), when a test says
  // one: another name is name_mismatch (P4-18).
  readonly pairingCodeNames = new Map<string, string>();
  // "Renew now" (P4-18): how often the agent was asked, and whether a request is still with it.
  renewCalls = 0;
  renewRunning = false;
  // The box's updates (P5-11): the list the agent published (without `operationOpen`), whether
  // an operation is open, and what the admin asked for.
  boxUpdates: Record<string, unknown> | null = null;
  // Backups to the USB stick (P5-12): the list GET /box/backups answers (null: the agent has
  // published none), what the admin asked for, and — in setup mode — the takeover the agent
  // offers (null: no stick), every takeover asked for, and the file a refusal names.
  boxBackups: Record<string, unknown> | null = null;
  backupNows = 0;
  readonly stickActions: string[] = [];
  takeoverOffer: Record<string, unknown> | null = null;
  // The box agent answers nothing (P5-28): the takeover offer is waited for, by this hub's
  // clock, for agentWaitMs and then answered 504 agent_timeout, as the hub does.
  agentSilent = false;
  agentWaitMs = 30_000;
  readonly takeovers: { copy: string; boxName: string; encryptedKey: string }[] = [];
  takeoverRefusal: string | null = null;
  operationOpen = false;
  updateChecks = 0;
  readonly updateInstalls: { tag: string; confirmed: boolean }[] = [];
  rebootFlag = false;
  factoryResetFlag = false;
  readonly auditKinds: string[] = [];
  deviceNames = new Map<string, string>();
  // The hubs this one announces after itself (the peers).
  peers: HubLink[] = [];
  readonly devices = new Map<string, FakeDevice>();
  // Devices that have logged in with the password once (no password asked again).
  readonly knownDevices = new Set<string>();
  // Session token → deviceId.
  readonly sessions = new Map<string, string>();
  readonly entries = new Map<string, JournalEntry>();
  readonly incidents = new Map<string, Incident>();
  readonly register = new Map<string, RegisterEntry>();
  // Register entries a test has this hub refuse (`invalid_schema`), by id (P5-16).
  readonly refuseRegister = new Set<string>();
  // Entries a test has this hub refuse (`invalid_schema`), by id (P5-24).
  readonly refuseEntries = new Set<string>();
  // Incidents a test has this hub refuse (`invalid_schema`), by id (P5-28).
  readonly refuseIncidents = new Set<string>();
  // Objects (entries, incidents, register entries) a test has this hub refuse as if it could
  // not read their id (P5-28): `invalid_schema` under the id "", with the list and the place.
  readonly refuseUnread = new Set<string>();
  // How many of the next pushes this hub answers `503 store_unavailable` (P5-26): its store
  // stayed busy past its wait, and nothing of the push was written.
  storeBusyPushes = 0;
  readonly invitations = new Map<string, FakeInvitation>();
  // The last journal verification this hub ran (P5-10): GET answers it, POST runs a new one.
  lastVerification: JournalVerification | null = null;
  readonly nonces = new Set<string>();
  readonly requests: Request[] = [];
  readonly streams = new Set<FakeEventSource>();
  readonly events: { seq: number; event: string; data: unknown }[] = [];
  eventSeq = 0;
  radioState: RadioState | null = null;
  // The clock the hub stamps its answers with; the tests move it.
  now: () => number = () => Date.now();
  private counter = 0;

  constructor(options: FakeHubOptions) {
    this.origin = options.origin;
    this.role = options.role;
    this.name = options.name;
    this.hubId = options.hubId;
    this.associationId = options.associationId ?? DEFAULT_ASSOCIATION;
    this.associationData = {
      staffPasswordHash: FAKE_HASH,
      adminPasswordHash: FAKE_HASH,
      requireSignatures: true,
      updatedAt: DEVICE_UPDATED_AT,
    };
    this.hasRadio = options.hasRadio ?? options.role === "box";
    this.clockTrust = options.clockTrust ?? "unknown";
    this.staffPassword = options.staffPassword ?? STAFF_PASSWORD;
    this.adminPassword = options.adminPassword ?? ADMIN_PASSWORD;
    this.setupPassword = options.setupPassword ?? SETUP_PASSWORD;
    this.mode = options.mode ?? "operational";
    this.domain = options.domain ?? "bcentral.dk";
  }

  // The agent's presence window: a press on the box's button, ten minutes.
  pressButton(open = true): void {
    const until = open ? new Date(this.now() + 10 * 60_000).toISOString() : null;
    this.boxStatus = {
      ...(this.boxStatus ?? { mode: this.mode, at: new Date(this.now()).toISOString() }),
      presence: { open, until },
    };
  }

  // The contract's BoxStatus as the hub merges it: the file (or the hub's little), the peers.
  private status(): Record<string, unknown> {
    const base = this.boxStatus ?? {
      mode: this.mode,
      at: new Date(this.now()).toISOString(),
      presence: { open: false, until: null },
    };
    return {
      ...base,
      ...(this.lastApply === null ? {} : { lastApply: this.lastApply }),
      peers: this.peerRows,
    };
  }

  private deviceRow(device: FakeDevice): Record<string, unknown> {
    return {
      deviceId: device.deviceId,
      associationId: this.associationId,
      name: this.deviceNames.get(device.deviceId) ?? "test device",
      role: device.role,
      publicKey: device.publicKey,
      ...(device.previousKeys !== undefined && device.previousKeys.length > 0
        ? { previousKeys: device.previousKeys }
        : {}),
      enrolledAt: "2026-12-05T10:00:00Z",
      enrolledBy: { kind: device.enrolledBy ?? "invitation" },
      enrolledOnHub: this.hubId,
      revoked: device.revoked,
      ...(device.revoked ? { revokedAt: new Date(this.now()).toISOString() } : {}),
      updatedAt: device.updatedAt ?? DEVICE_UPDATED_AT,
      lastSeenAt: new Date(this.now()).toISOString(),
    };
  }

  // The ingest rule's signature step (P4-16), as the hub judges it: an unsigned entry is
  // signature_required (every fake association requires signatures), a signature that verifies
  // against none of the device's keys is bad_signature, else null. With `at` (a client's push,
  // P5-10) a signature by a previous key past its validUntil is key_rotated; without it (the
  // verifier) a previous key verifies for ever.
  private async judgeSignature(
    entry: JournalEntry,
    device: FakeDevice,
    at: number | null = null,
  ): Promise<string | null> {
    if (entry.signature === undefined) {
      return "signature_required";
    }
    const message = entrySigningMessage(entry as unknown as Record<string, unknown>);
    if (await verify(device.publicKey, message, entry.signature)) {
      return null;
    }
    for (const previous of device.previousKeys ?? []) {
      if (await verify(previous, message, entry.signature)) {
        return at === null || at <= Date.parse(previous.validUntil) ? null : "key_rotated";
      }
    }
    return "bad_signature";
  }

  // POST /box/verify-journal as the hub computes it: every held entry against the devices.
  async verifyJournal(): Promise<JournalVerification> {
    const failures: VerificationFailure[] = [];
    const perDevice = new Map<
      string,
      { entries: number; verified: number; failed: number; unsigned: number; maxSeq: number }
    >();
    const unknown = new Set<string>();
    let verified = 0;
    let unsigned = 0;
    let signedByRevoked = 0;
    const seqs = new Map<string, number[]>();
    for (const entry of this.entries.values()) {
      const counts = perDevice.get(entry.deviceId) ?? {
        entries: 0,
        verified: 0,
        failed: 0,
        unsigned: 0,
        maxSeq: 0,
      };
      perDevice.set(entry.deviceId, counts);
      counts.entries += 1;
      counts.maxSeq = Math.max(counts.maxSeq, entry.deviceSeq);
      seqs.set(entry.deviceId, [...(seqs.get(entry.deviceId) ?? []), entry.deviceSeq]);
      const device = this.devices.get(entry.deviceId);
      const failure = (reason: VerificationFailure["reason"]) =>
        failures.push({
          id: entry.id,
          deviceId: entry.deviceId,
          deviceSeq: entry.deviceSeq,
          reason,
        });
      if (device === undefined) {
        unknown.add(entry.deviceId);
        counts.failed += 1;
        failure("unknown_device");
        continue;
      }
      const verdict = await this.judgeSignature(entry, device);
      if (verdict === "signature_required") {
        unsigned += 1;
        counts.unsigned += 1;
        failure("unsigned");
      } else if (verdict === "bad_signature") {
        counts.failed += 1;
        failure("bad_signature");
      } else {
        verified += 1;
        counts.verified += 1;
        if (device.revoked) {
          signedByRevoked += 1;
        }
      }
    }
    const gaps: JournalVerification["gaps"] = [];
    for (const [deviceId, list] of seqs) {
      let previous = 0;
      for (const seq of [...list].sort((a, b) => a - b)) {
        if (seq > previous + 1) {
          gaps.push({ deviceId, afterSeq: previous, beforeSeq: seq });
        }
        previous = seq;
      }
    }
    const failed = failures.filter((f) => f.reason === "bad_signature").length;
    return {
      at: new Date(this.now()).toISOString(),
      ok: failed === 0 && unsigned === 0 && unknown.size === 0,
      entries: this.entries.size,
      verified,
      failed,
      unsigned,
      unknownDevices: unknown.size,
      signedByRevoked,
      failures,
      gaps,
      devices: [...perDevice.entries()]
        .sort(([a], [b]) => (a < b ? -1 : 1))
        .map(([deviceId, counts]) => {
          const device = this.devices.get(deviceId);
          return {
            deviceId,
            name:
              device === undefined ? deviceId : (this.deviceNames.get(deviceId) ?? "test device"),
            role: device?.role ?? "",
            known: device !== undefined,
            revoked: device?.revoked ?? false,
            ...counts,
          };
        }),
    };
  }

  // The hub's stamp for a client's write (P5-02): its own clock, one millisecond after the
  // version it replaces when the clock is not past that.
  private stampAfter(held: { updatedAt: string } | undefined): string {
    const floor = held === undefined ? Number.NEGATIVE_INFINITY : Date.parse(held.updatedAt) + 1;
    return new Date(Math.max(this.now(), floor)).toISOString();
  }

  private mintId(): string {
    const id = `01JEJ0000000000000000${String(++this.counter).padStart(5, "0")}`
      .slice(0, 26)
      .toUpperCase();
    return id.replace(/[ILOU]/g, "X");
  }

  // --- what a test does to a hub ---------------------------------------------------------

  // The hub holds an entry of its own (a radio fact) and tells its clients.
  hold(entry: JournalEntry, publish = true): void {
    this.entries.set(entry.id, entry);
    if (publish) {
      this.publish("entry", entry);
    }
  }

  holdRegister(entry: RegisterEntry, publish = true): void {
    const held = this.register.get(entry.id);
    if (held === undefined || Date.parse(entry.updatedAt) > Date.parse(held.updatedAt)) {
      this.register.set(entry.id, entry);
      if (publish) {
        this.publish("register", entry);
      }
    }
  }

  holdIncident(incident: Incident, publish = true): void {
    const held = this.incidents.get(incident.id);
    if (held === undefined || Date.parse(incident.updatedAt) > Date.parse(held.updatedAt)) {
      this.incidents.set(incident.id, incident);
      if (publish) {
        this.publish("incident", incident);
      }
    }
  }

  publish(event: string, data: unknown): number {
    this.eventSeq += 1;
    const seq = this.eventSeq;
    this.events.push({ seq, event, data });
    for (const stream of [...this.streams]) {
      stream.deliver(seq, event, data);
    }
    return seq;
  }

  heartbeat(): void {
    for (const stream of [...this.streams]) {
      stream.deliver(this.eventSeq, "heartbeat", { at: new Date(this.now()).toISOString() });
    }
  }

  // Every stream on this hub closes (the hub restarted, the network dropped).
  dropStreams(): void {
    for (const stream of [...this.streams]) {
      stream.fail();
    }
  }

  enrolDevice(device: FakeDevice): void {
    this.devices.set(device.deviceId, device);
  }

  mintInvitation(code: string, expiresAt: string, forDeviceId?: string): void {
    this.invitations.set(code, {
      expiresAt,
      used: false,
      ...(forDeviceId !== undefined ? { forDeviceId } : {}),
    });
  }

  // The peer round (contract/sync-protocol.md "One round between hubs"), mocked: the union of
  // the two hubs' entries, incidents, register and devices, both ways.
  static peerSync(a: FakeHub, b: FakeHub): void {
    for (const [from, to] of [
      [a, b],
      [b, a],
    ] as const) {
      for (const entry of from.entries.values()) {
        if (!to.entries.has(entry.id)) {
          to.hold(entry);
        }
      }
      for (const incident of from.incidents.values()) {
        to.holdIncident(incident);
      }
      for (const entry of from.register.values()) {
        to.holdRegister(entry);
      }
      for (const device of from.devices.values()) {
        if (!to.devices.has(device.deviceId)) {
          to.devices.set(device.deviceId, device);
        }
      }
    }
  }

  // POST /sync/association as a peer hub's session gets it answered: the newest version is
  // kept, and the answer is what this hub holds after that.
  pushAssociation(data: Record<string, unknown>): Record<string, unknown> {
    this.requests.push({ method: "POST", path: "/sync/association", body: data });
    this.associationPushes.push(data);
    if (
      Date.parse(data["updatedAt"] as string) >
      Date.parse(this.associationData["updatedAt"] as string)
    ) {
      this.associationData = { ...data };
    }
    return { ...this.associationData };
  }

  // Whether the hub holds no journal entry, no incident and no register row: the one condition
  // under which a box takes its peer's association id (P5-15).
  holdsNoJournal(): boolean {
    return this.entries.size === 0 && this.incidents.size === 0 && this.register.size === 0;
  }

  requestsTo(path: string): Request[] {
    return this.requests.filter(
      (request) => request.path === path || request.path.startsWith(path + "?"),
    );
  }

  paths(): string[] {
    return this.requests.map((request) => `${request.method} ${request.path.split("?")[0]}`);
  }

  // --- the routes ------------------------------------------------------------------------

  // GET /sync/summary as the hub answers it (public: a test reads the hub's watermarks).
  summary() {
    const marks = new Map<string, number>();
    for (const entry of this.entries.values()) {
      marks.set(entry.deviceId, Math.max(marks.get(entry.deviceId) ?? 0, entry.deviceSeq));
    }
    const newest = (items: Iterable<{ updatedAt: string }>) => {
      let latest: string | null = null;
      for (const item of items) {
        if (latest === null || Date.parse(item.updatedAt) > Date.parse(latest)) {
          latest = item.updatedAt;
        }
      }
      return latest;
    };
    return {
      hubId: this.hubId,
      devices: [...marks.entries()].map(([deviceId, maxSeq]) => ({ deviceId, maxSeq })),
      incidentsUpdatedAt: newest(this.incidents.values()),
      registerUpdatedAt: newest(this.register.values()),
      devicesUpdatedAt: newest(
        [...this.devices.values()].map((d) => ({ updatedAt: d.updatedAt ?? DEVICE_UPDATED_AT })),
      ),
      eventSeq: this.eventSeq,
    };
  }

  private me(deviceId: string | null) {
    const self: HubLink = { url: this.origin, role: this.role, name: this.name, hubId: this.hubId };
    const device = deviceId === null ? undefined : this.devices.get(deviceId);
    const me: Record<string, unknown> = {
      authenticated: device !== undefined,
      hubId: this.hubId,
      hubRole: this.role,
      mode: this.mode,
      appVersion: "test",
      hasRadio: this.hasRadio,
      clockTrust: this.clockTrust,
      hubs: device === undefined ? [self] : [self, ...this.peers],
    };
    if (device !== undefined) {
      me["role"] = device.role;
      me["deviceId"] = device.deviceId;
      me["deviceName"] = "test device";
      me["associationId"] = this.associationId;
    }
    return me;
  }

  private error(status: number, code: string, message: string, details?: Record<string, unknown>) {
    return { status, body: { code, message, ...(details === undefined ? {} : { details }) } };
  }

  async handle(
    method: string,
    url: URL,
    body: unknown,
    cookie: string | null,
  ): Promise<{ status: number; body: unknown; setCookie?: string }> {
    const path = url.pathname;
    this.requests.push({ method, path: path + url.search, body });
    const deviceId = cookie === null ? null : (this.sessions.get(cookie) ?? null);
    const device = deviceId === null ? undefined : this.devices.get(deviceId);
    // The wizard's session on a box in setup mode (the setup cookie shares the jar).
    const setupSession = cookie !== null && this.mode === "setup" && this.setupSessions.has(cookie);
    const adminOrSetup = setupSession || device?.role === "admin";

    if (path === "/healthz") {
      return { status: 200, body: { ok: true } };
    }
    if (path === "/version") {
      return {
        status: 200,
        body: {
          hubVersion: "test",
          appVersion: "test",
          imageVersion: "0.5.0",
          contractVersion: "1.0.0",
        },
      };
    }
    if (path === "/.well-known/bcentral-hub.json") {
      return {
        status: 200,
        body: {
          hubId: this.hubId,
          name: this.name,
          hubRole: this.role,
          associationId: this.associationId,
          publicKey: { kty: "EC", crv: "P-256", x: "x".repeat(43), y: "y".repeat(43) },
          domain: this.domain,
          appVersion: "test",
          hubVersion: "test",
        },
      };
    }
    // The one box route without a session (P4-18): the presence window of a box in setup mode.
    if (path === "/box/presence") {
      if (this.role !== "box" || this.mode !== "setup") {
        return this.error(404, "not_found", "No such id in this association.");
      }
      return { status: 200, body: this.status()["presence"] };
    }
    // The takeover from a stick (P5-12): setup mode and the button, no session.
    if (path === "/box/backups/takeover") {
      if (this.role !== "box" || this.mode !== "setup") {
        return this.error(404, "not_found", "No such id in this association.");
      }
      if (!(this.status()["presence"] as { open: boolean }).open) {
        return this.error(403, "presence_required", "Press the box's button.");
      }
      if (method === "GET" && this.agentSilent) {
        const asked = this.now();
        while (this.now() - asked < this.agentWaitMs) {
          await agentPoll(5);
        }
        return this.error(
          504,
          "agent_timeout",
          `The box agent did not answer within ${String(this.agentWaitMs / 1000)} s.`,
        );
      }
      if (method === "GET") {
        return this.takeoverOffer === null
          ? this.error(404, "no_stick", "No stick with copies is plugged in.")
          : { status: 200, body: this.takeoverOffer };
      }
      const asked = body as { copy: string; boxName: string; encryptedKey: string };
      this.takeovers.push(asked);
      if (this.takeoverRefusal !== null) {
        return this.error(409, "takeover_refused", `${this.takeoverRefusal}: refused`, {
          file: this.takeoverRefusal,
        });
      }
      this.boxStatus = {
        ...this.status(),
        backup: {
          stick: { present: true, known: false, label: "BACKUP", freeBytes: null },
          last: null,
          newestGoodAt: null,
          nextCheckAt: null,
          copies: 0,
          running: true,
          takeover: { state: "restoring", copy: asked.copy, message: null },
        },
      };
      return { status: 202, body: null };
    }
    if (path === "/auth/me") {
      if (setupSession) {
        return {
          status: 200,
          body: {
            ...this.me(null),
            authenticated: true,
            associationId: this.associationId,
          },
        };
      }
      return { status: 200, body: this.me(deviceId) };
    }
    // In setup mode nothing but auth, box, pairing and discovery is served.
    if (
      this.mode === "setup" &&
      !path.startsWith("/auth/") &&
      !path.startsWith("/box/") &&
      path !== "/peers/pair"
    ) {
      return this.error(503, "setup_mode", "The box is in setup mode.");
    }
    if (
      path === "/auth/login" &&
      method === "POST" &&
      (body as { setupPassword?: string }).setupPassword !== undefined
    ) {
      if (this.mode !== "setup") {
        return this.error(400, "invalid_body", "A setup login is accepted in setup mode only.", {
          pointer: "/setupPassword",
        });
      }
      const presence = (this.status()["presence"] as { open: boolean }).open;
      if (!presence) {
        return this.error(
          403,
          "presence_required",
          "Press the box's button and try again within ten minutes.",
        );
      }
      if ((body as { setupPassword: string }).setupPassword !== this.setupPassword) {
        return this.error(401, "bad_password", "Wrong setup password.");
      }
      const token = `s${++this.counter}`;
      this.setupSessions.add(token);
      this.auditKinds.push("login:setup");
      return {
        status: 200,
        body: {
          ...this.me(null),
          authenticated: true,
          associationId: this.associationId,
        },
        setCookie: token,
      };
    }
    const boxAnswer = await this.boxRoutes(method, path, body, device, setupSession, adminOrSetup);
    if (boxAnswer !== null) {
      return boxAnswer;
    }
    if (path === "/auth/challenge") {
      const nonce = `n${String(++this.counter).padStart(42, "0")}`;
      this.nonces.add(nonce);
      return {
        status: 200,
        body: { nonce, expiresAt: new Date(this.now() + 60_000).toISOString() },
      };
    }
    if (path === "/auth/enroll" && method === "POST") {
      const request = body as {
        code?: string;
        adminPassword?: string;
        deviceName: string;
        publicKey: JsonWebKey;
        deviceId?: string;
      };
      // The two proofs (P4-10, P4-18): a code or the admin password; a setup session is none.
      let role: "staff" | "admin" = "staff";
      let enrolledBy: FakeDevice["enrolledBy"] = "invitation";
      let invitation: FakeInvitation | undefined;
      if (request.code !== undefined) {
        invitation = this.invitations.get(request.code);
        if (invitation === undefined) {
          return this.error(403, "bad_code", "Wrong code.");
        }
        if (invitation.used) {
          return this.error(410, "code_used", "This code has been used.");
        }
        if (Date.parse(invitation.expiresAt) <= this.now()) {
          return this.error(410, "code_expired", "This code has expired.");
        }
      } else if (request.adminPassword !== undefined) {
        if (request.adminPassword !== this.adminPassword) {
          return this.error(403, "bad_password", "Wrong admin password.");
        }
        role = "admin";
        enrolledBy = "admin";
      } else {
        return this.error(400, "invalid_body", "One of code or adminPassword is required.", {
          pointer: "",
        });
      }
      const thumbprint = JSON.stringify([request.publicKey.x, request.publicKey.y]);
      for (const known of this.devices.values()) {
        if (JSON.stringify([known.publicKey.x, known.publicKey.y]) === thumbprint) {
          return this.error(409, "public_key_in_use", "This key is already an enrolled device.");
        }
      }
      // A re-enrolment (P4-16): the known device keeps its id, its key goes to previousKeys.
      // A code decides the id (P5-10): one minted for a device makes the newcomer that device,
      // one minted for nobody (or for another) cannot keep an id — code_not_for_device, and
      // the code is not spent.
      const named = invitation?.forDeviceId;
      const claimed = request.deviceId ?? named;
      if (claimed !== undefined) {
        const held = this.devices.get(claimed);
        if (held === undefined) {
          return this.error(403, "device_not_enrolled", "No device with this id is enrolled here.");
        }
        if (held.revoked) {
          return this.error(403, "device_revoked", "This device has been revoked.");
        }
        if (held.role !== role) {
          return this.error(403, "role_not_claimable", "The proof gives another role.");
        }
        if (invitation !== undefined && named !== claimed) {
          return this.error(403, "code_not_for_device", "This code was not made for this device.");
        }
        if (invitation !== undefined) {
          invitation.used = true;
        }
        held.previousKeys = [
          ...(held.previousKeys ?? []),
          {
            ...held.publicKey,
            validUntil: new Date(this.now() + PREVIOUS_KEY_LIFETIME_MS).toISOString(),
          },
        ];
        held.publicKey = request.publicKey;
        held.updatedAt = new Date(this.now()).toISOString();
        this.deviceNames.set(held.deviceId, request.deviceName);
        this.knownDevices.add(held.deviceId);
        this.auditKinds.push(`enrolled:${enrolledBy} re-enrolled`);
        const token = `t${++this.counter}`;
        this.sessions.set(token, held.deviceId);
        return {
          status: 201,
          body: { deviceId: held.deviceId, role, associationId: this.associationId },
          setCookie: token,
        };
      }
      if (invitation !== undefined) {
        invitation.used = true;
      }
      const minted = this.mintId();
      this.devices.set(minted, {
        deviceId: minted,
        publicKey: request.publicKey,
        role,
        revoked: false,
        enrolledBy,
      });
      this.deviceNames.set(minted, request.deviceName);
      this.knownDevices.add(minted);
      this.auditKinds.push(`enrolled:${enrolledBy}`);
      // The real hub publishes a `device` event here too; the fake does not, so the sync tests'
      // "the box published nothing before this round" (eventSeq 0) stands.
      const token = `t${this.counter}`;
      this.sessions.set(token, minted);
      return {
        status: 201,
        body: { deviceId: minted, role, associationId: this.associationId },
        setCookie: token,
      };
    }
    if (path === "/auth/login" && method === "POST") {
      const request = body as {
        deviceId: string;
        unixTime: number;
        signature: string;
        nonce: string;
        password?: string;
      };
      const known = this.devices.get(request.deviceId);
      if (known === undefined) {
        return this.error(403, "device_not_enrolled", "This device is not enrolled on this hub.");
      }
      if (!this.nonces.delete(request.nonce)) {
        return this.error(401, "bad_nonce", "The nonce is unknown, used or expired.");
      }
      if (
        !(await verify(
          known.publicKey,
          `${request.nonce}|${this.origin}|${request.unixTime}`,
          request.signature,
        ))
      ) {
        return this.error(401, "bad_signature", "The signature does not verify.");
      }
      if (known.revoked) {
        return this.error(403, "device_revoked", "This device has been revoked.");
      }
      if (!this.knownDevices.has(known.deviceId)) {
        if (request.password === undefined) {
          return this.error(401, "password_required", "Send the staff password.");
        }
        if (request.password !== this.staffPassword) {
          return this.error(401, "bad_password", "Wrong password.");
        }
        this.knownDevices.add(known.deviceId);
      }
      const token = `t${++this.counter}`;
      this.sessions.set(token, known.deviceId);
      return { status: 200, body: this.me(known.deviceId), setCookie: token };
    }
    if (path === "/auth/logout" && method === "POST") {
      if (cookie !== null) {
        this.sessions.delete(cookie);
      }
      return { status: 204, body: null };
    }

    // Everything below needs a session.
    if (device === undefined) {
      return this.error(401, "session_required", "Log in.");
    }
    if (path === "/auth/invitations" && method === "POST") {
      // An optional body names the device the code is for (P5-10): a staff device, not revoked.
      const forDeviceId = (body as { forDeviceId?: string } | null)?.forDeviceId;
      if (forDeviceId !== undefined) {
        const target = this.devices.get(forDeviceId);
        if (target === undefined) {
          return this.error(404, "not_found", "No such device.");
        }
        if (target.revoked) {
          return this.error(403, "device_revoked", "This device has been revoked.");
        }
        if (target.role !== "staff") {
          return this.error(403, "role_not_claimable", "A code gives the staff role.");
        }
      }
      const code = String(100000 + (++this.counter % 900000));
      const expiresAt = new Date(this.now() + 5 * 60_000).toISOString();
      this.mintInvitation(code, expiresAt, forDeviceId);
      this.auditKinds.push(
        forDeviceId === undefined
          ? "invitation_minted"
          : `invitation_minted for device ${forDeviceId}`,
      );
      return {
        status: 201,
        body: {
          code,
          expiresAt,
          role: "staff",
          ...(forDeviceId !== undefined ? { forDeviceId } : {}),
        },
      };
    }
    if (path === "/sync/summary") {
      return { status: 200, body: this.summary() };
    }
    // The association's own data (P5-02): peer hubs only. No fake device has the hub role; a
    // fake box pushes through pushAssociation at pairing.
    if (path === "/sync/association" && method === "POST") {
      return this.error(403, "hub_role_required", "A hub session is required here.");
    }
    if (path === "/sync/since") {
      const wanted = url.searchParams.get("device") ?? "";
      const seq = Number(url.searchParams.get("seq") ?? "0");
      const limit = Number(url.searchParams.get("limit") ?? "500");
      const all = [...this.entries.values()]
        .filter((entry) => entry.deviceId === wanted)
        .sort((a, b) => a.deviceSeq - b.deviceSeq);
      if (all.length === 0) {
        return this.error(404, "not_found", "No such device.");
      }
      const above = all.filter((entry) => entry.deviceSeq > seq);
      const page = above.slice(0, limit);
      const last = page[page.length - 1];
      return {
        status: 200,
        body: {
          hubId: this.hubId,
          deviceId: wanted,
          entries: page,
          nextSeq: above.length > page.length && last !== undefined ? last.deviceSeq : null,
        },
      };
    }
    if (path === "/sync/register" || path === "/sync/incidents") {
      const since = url.searchParams.get("since");
      const field = path === "/sync/register" ? "register" : "incidents";
      const source: Iterable<{ updatedAt: string; id: string }> =
        field === "register" ? this.register.values() : this.incidents.values();
      const items = [...source]
        .filter((item) => since === null || Date.parse(item.updatedAt) > Date.parse(since))
        .sort(
          (a, b) => Date.parse(a.updatedAt) - Date.parse(b.updatedAt) || (a.id < b.id ? -1 : 1),
        );
      return { status: 200, body: { [field]: items, next: null } };
    }
    if (path === "/sync/devices" && method === "GET") {
      const since = url.searchParams.get("since");
      const rows = [...this.devices.values()]
        .map((row) => this.deviceRow(row))
        .filter(
          (row) => since === null || Date.parse(row["updatedAt"] as string) > Date.parse(since),
        )
        .map((row) => {
          const synced = { ...row };
          delete synced["lastSeenAt"];
          return synced;
        })
        .sort((a, b) =>
          (a["updatedAt"] as string) < (b["updatedAt"] as string)
            ? -1
            : (a["deviceId"] as string) < (b["deviceId"] as string)
              ? -1
              : 1,
        );
      return { status: 200, body: { devices: rows, next: null } };
    }
    if (path === "/sync/entries" && method === "POST") {
      if (this.storeBusyPushes > 0) {
        this.storeBusyPushes--;
        return this.error(503, "store_unavailable", "The store is busy. Send the request again.", {
          retryAfterSeconds: 10,
        });
      }
      const envelope = body as Envelope;
      let accepted = 0;
      let known = 0;
      const rejected: {
        id: string;
        kind: string;
        reason: string;
        pointer?: string;
        list?: string;
        index?: number;
      }[] = [];
      // The hub's answer for an object whose id it could not read (P5-28).
      const unread = (kind: string, list: string, index: number) => ({
        id: "",
        kind,
        reason: "invalid_schema",
        pointer: "/id",
        list,
        index,
      });
      for (const [index, entry] of envelope.entries.entries()) {
        if (this.refuseUnread.has(entry.id)) {
          rejected.push(unread("entry", "entries", index));
          continue;
        }
        // The hub's order (P4-16): the device must be known, the signature must verify, then
        // the questions of who pushes.
        if (this.refuseEntries.has(entry.id)) {
          rejected.push({ id: entry.id, kind: "entry", reason: "invalid_schema" });
          continue;
        }
        const named = this.devices.get(entry.deviceId);
        if (named === undefined) {
          rejected.push({ id: entry.id, kind: "entry", reason: "unknown_device" });
          continue;
        }
        const verdict = await this.judgeSignature(entry, named, this.now());
        if (verdict !== null) {
          rejected.push({ id: entry.id, kind: "entry", reason: verdict });
          continue;
        }
        if (entry.deviceId !== device.deviceId) {
          rejected.push({ id: entry.id, kind: "entry", reason: "not_your_device" });
          continue;
        }
        if (
          entry.type === "message_in" ||
          (entry.type === "status_change" &&
            ["sent", "delivered", "given_up"].includes(entry.newStatus ?? ""))
        ) {
          rejected.push({ id: entry.id, kind: "entry", reason: "hub_only" });
          continue;
        }
        // An entry of an incident the hub does not hold and the envelope does not bring.
        if (
          !this.incidents.has(entry.incidentId) &&
          !envelope.incidents.some((incident) => incident.id === entry.incidentId)
        ) {
          rejected.push({ id: entry.id, kind: "entry", reason: "unknown_incident" });
          continue;
        }
        if (this.entries.has(entry.id)) {
          known += 1;
          continue;
        }
        this.hold(entry);
        accepted += 1;
      }
      // A client's incidents and register entries (P5-02, P5-16): the `updatedAt` it sent is
      // not asked. What reads the same as the held version is known and the held stamp stays;
      // anything else is stored under this hub's clock, never at or before the stamp it
      // replaces. The answer names the stamp of each, accepted or known.
      const stamped: { id: string; kind: "incident" | "register"; updatedAt: string }[] = [];
      for (const [index, incident] of envelope.incidents.entries()) {
        if (this.refuseUnread.has(incident.id)) {
          rejected.push(unread("incident", "incidents", index));
          continue;
        }
        if (this.refuseIncidents.has(incident.id)) {
          rejected.push({ id: incident.id, kind: "incident", reason: "invalid_schema" });
          continue;
        }
        const held = this.incidents.get(incident.id);
        if (held !== undefined && sameContent(held, incident)) {
          known += 1;
          stamped.push({ id: held.id, kind: "incident", updatedAt: held.updatedAt });
          continue;
        }
        const stored = { ...incident, updatedAt: this.stampAfter(held) };
        this.incidents.set(stored.id, stored);
        this.publish("incident", stored);
        accepted += 1;
        stamped.push({ id: stored.id, kind: "incident", updatedAt: stored.updatedAt });
      }
      for (const [index, entry] of envelope.register.entries()) {
        if (this.refuseUnread.has(entry.id)) {
          rejected.push(unread("register", "register", index));
          continue;
        }
        if (this.refuseRegister.has(entry.id)) {
          rejected.push({ id: entry.id, kind: "register", reason: "invalid_schema" });
          continue;
        }
        const held = this.register.get(entry.id);
        if (held !== undefined && sameContent(held, entry)) {
          known += 1;
          stamped.push({ id: held.id, kind: "register", updatedAt: held.updatedAt });
          continue;
        }
        const stored = { ...entry, updatedAt: this.stampAfter(held) };
        this.register.set(stored.id, stored);
        this.publish("register", stored);
        accepted += 1;
        stamped.push({ id: stored.id, kind: "register", updatedAt: stored.updatedAt });
      }
      return { status: 200, body: { accepted, known, rejected, stamped } };
    }
    if (path === "/radio/state") {
      if (!this.hasRadio) {
        const box = this.peers.find((peer) => peer.role === "box");
        return this.error(503, "no_radio_here", "This hub has no radio.", {
          ...(box === undefined ? {} : { radioHubUrl: box.url }),
        });
      }
      return { status: 200, body: this.radioState };
    }
    // The admin's routes (P4-10).
    if (path === "/admin/devices" && method === "GET") {
      if (device.role !== "admin") {
        return this.error(403, "admin_role_required", "An admin session is required here.");
      }
      return { status: 200, body: [...this.devices.values()].map((row) => this.deviceRow(row)) };
    }
    if (path.startsWith("/admin/devices/") && method === "DELETE") {
      if (device.role !== "admin") {
        return this.error(403, "admin_role_required", "An admin session is required here.");
      }
      const target = this.devices.get(path.slice("/admin/devices/".length));
      if (target === undefined) {
        return this.error(404, "not_found", "No such device.");
      }
      target.revoked = true;
      for (const [token, id] of [...this.sessions.entries()]) {
        if (id === target.deviceId) {
          this.sessions.delete(token);
        }
      }
      this.auditKinds.push("device_revoked");
      const row = this.deviceRow(target);
      this.publish("device", row);
      return { status: 200, body: row };
    }
    if (path === "/admin/password" && method === "POST") {
      if (device.role !== "admin") {
        return this.error(403, "admin_role_required", "An admin session is required here.");
      }
      const request = body as { role: "staff" | "admin"; newPassword: string };
      if (request.newPassword.length < 12) {
        return this.error(400, "invalid_body", "newPassword is too short.", {
          pointer: "/newPassword",
        });
      }
      this.passwordChanges.push(request);
      for (const [token, id] of [...this.sessions.entries()]) {
        if (this.devices.get(id)?.role === request.role) {
          this.sessions.delete(token);
        }
      }
      return { status: 204, body: null };
    }
    if (path === "/peers" && method === "GET") {
      return { status: 200, body: this.peerRows };
    }
    if (/^\/peers\/[^/]+\/sync-now$/.test(path) && method === "POST") {
      if (device.role !== "admin") {
        return this.error(403, "admin_role_required", "An admin session is required here.");
      }
      // P4-12: the round starts when the agent says the uplink is up; the row says syncing
      // and goes out as a `peer` event. The round itself is the real hub's.
      const peer = this.peerRows.find((row) => row["id"] === path.split("/")[2]);
      if (peer === undefined) {
        return this.error(404, "not_found", "No such id in this association.");
      }
      const uplink = this.boxStatus?.["uplink"] as { up?: boolean } | undefined;
      if (uplink?.up !== true) {
        return this.error(409, "uplink_down", "The box's uplink is down.");
      }
      peer["syncing"] = true;
      peer["updatedAt"] = new Date(this.now()).toISOString();
      this.publish("peer", peer);
      return { status: 202, body: peer };
    }
    return this.error(404, "not_found", `no route ${method} ${path}`);
  }

  readonly passwordChanges: { role: "staff" | "admin"; newPassword: string }[] = [];

  // /box/* and /peers/pair, for an admin device or the wizard's setup session (P4-10). Null
  // when the path is not one of these.
  private async boxRoutes(
    method: string,
    path: string,
    body: unknown,
    device: FakeDevice | undefined,
    setupSession: boolean,
    adminOrSetup: boolean,
  ): Promise<{ status: number; body: unknown } | null> {
    if (!path.startsWith("/box/") && path !== "/peers/pair" && path !== "/peers/pair/preview") {
      return null;
    }
    if (device === undefined && !setupSession) {
      return this.error(401, "session_required", "Log in.");
    }
    if (this.role !== "box") {
      return this.error(501, "not_a_box", "This hub is not a box.");
    }
    if (path === "/box/status") {
      return { status: 200, body: this.status() };
    }
    // The verification (P5-10): POST runs it and keeps the report, GET answers the kept one.
    if (path === "/box/verify-journal" && (method === "GET" || method === "POST")) {
      if (device === undefined) {
        return this.error(401, "session_required", "A device session is required here.");
      }
      if (method === "POST") {
        this.lastVerification = await this.verifyJournal();
      }
      if (this.lastVerification === null) {
        return this.error(404, "not_found", "No verification has run since the hub started.");
      }
      return { status: 200, body: this.lastVerification };
    }
    if (!adminOrSetup) {
      return this.error(403, "admin_role_required", "An admin session is required here.");
    }
    if (path === "/box/config" && method === "GET") {
      return this.boxConfig === null
        ? this.error(404, "not_found", "Nothing saved yet.")
        : { status: 200, body: readable(this.boxConfig) };
    }
    if (path === "/box/config" && method === "PUT") {
      const config = body as Record<string, unknown>;
      // The hub's own checks, the ones the portal must never trip: the agent's SSID rule.
      const wifi = config["wifi"] as { ssid?: string } | undefined;
      if (wifi?.ssid !== undefined && /["#\\;]/.test(wifi.ssid)) {
        return this.error(400, "invalid_field", "The SSID would need escaping.", {
          pointer: "/wifi/ssid",
        });
      }
      for (const field of ["staffPassword", "adminPassword"] as const) {
        if (typeof config[field] === "string") {
          this.pendingPasswords[field === "staffPassword" ? "staff" : "admin"] = config[field];
          delete config[field];
        }
      }
      const certificate = config["certificate"] as { provider: string; token?: string };
      const stored = this.boxConfig?.["certificate"] as
        { provider: string; token?: string } | undefined;
      if (
        certificate.token === undefined &&
        stored?.token !== undefined &&
        stored.provider === certificate.provider
      ) {
        certificate.token = stored.token;
      }
      this.boxConfig = config;
      return { status: 200, body: readable(config) };
    }
    if (path === "/box/apply" && method === "POST") {
      if (this.boxConfig === null) {
        return this.error(404, "not_found", "Nothing saved yet.");
      }
      this.applyCalls += 1;
      const passwords =
        this.pendingPasswords.staff !== undefined || this.pendingPasswords.admin !== undefined
          ? "applied"
          : "unchanged";
      this.pendingPasswords = {};
      const items = APPLY_ITEMS.map((item) => ({
        item,
        result: item === "passwords" ? passwords : this.applyOutcome,
        reason: this.applyOutcome === "failed" && item !== "passwords" ? "the test said so" : null,
      }));
      this.lastApply = { at: new Date(this.now()).toISOString(), items, needsReboot: false };
      return { status: 200, body: this.lastApply };
    }
    if (path === "/box/reboot" && method === "POST") {
      if (device?.role !== "admin") {
        return this.error(401, "session_required", "A device session is required here.");
      }
      this.rebootFlag = true;
      return { status: 202, body: null };
    }
    if (path === "/box/certificate/renew" && method === "POST") {
      // P4-18: admin, operational mode, a saved configuration; 202 with the cert block as it
      // stands (the real agent runs lego in the background).
      if (device?.role !== "admin") {
        return this.error(401, "session_required", "A device session is required here.");
      }
      if (this.mode === "setup") {
        return this.error(503, "setup_mode", "The box is in setup mode.");
      }
      if (this.boxConfig === null) {
        return this.error(404, "not_found", "Nothing saved yet.");
      }
      if (this.renewRunning) {
        return this.error(409, "renewal_running", "A renewal request is with the box agent.");
      }
      this.renewCalls += 1;
      const cert = this.status()["cert"] ?? { name: "gvf.box.bcentral.dk", daysLeft: null };
      return { status: 202, body: cert };
    }
    if (path === "/box/updates" && method === "GET") {
      if (device?.role !== "admin") {
        return this.error(401, "session_required", "A device session is required here.");
      }
      if (this.boxUpdates === null) {
        return this.error(404, "not_found", "The box has published no list yet.");
      }
      return { status: 200, body: { ...this.boxUpdates, operationOpen: this.operationOpen } };
    }
    if (path === "/box/updates/check" && method === "POST") {
      if (device?.role !== "admin") {
        return this.error(401, "session_required", "A device session is required here.");
      }
      if ((this.boxStatus?.["uplink"] as { up?: boolean } | undefined)?.up !== true) {
        return this.error(503, "no_uplink", "The box has no uplink.");
      }
      this.updateChecks += 1;
      return { status: 202, body: null };
    }
    if (path === "/box/updates/install" && method === "POST") {
      if (device?.role !== "admin") {
        return this.error(401, "session_required", "A device session is required here.");
      }
      const asked = body as { tag?: string; confirmOpenOperation?: string };
      const releases = (this.boxUpdates?.["releases"] ?? []) as {
        tag: string;
        state: string;
        reason: string | null;
      }[];
      const release = releases.find((item) => item.tag === asked.tag);
      if (release === undefined) {
        return this.error(404, "not_found", "No such release.");
      }
      const update = this.boxStatus?.["update"] as { state?: string } | undefined;
      if (["downloading", "verifying", "writing", "rebooting"].includes(update?.state ?? "")) {
        return this.error(409, "update_running", "An update is being installed.");
      }
      if (release.state !== "newer" && release.state !== "older") {
        return this.error(409, "cannot_install", release.reason ?? "The box runs this version.");
      }
      if ((this.boxStatus?.["uplink"] as { up?: boolean } | undefined)?.up !== true) {
        return this.error(503, "no_uplink", "The box has no uplink.");
      }
      const confirmed = asked.confirmOpenOperation === "Indsatsen er åben — opdatér alligevel";
      if (this.operationOpen && !confirmed) {
        return this.error(409, "operation_open", "An operation is open.");
      }
      this.updateInstalls.push({ tag: release.tag, confirmed });
      return { status: 202, body: null };
    }
    if (path.startsWith("/box/backups")) {
      if (device?.role !== "admin") {
        return this.error(401, "session_required", "A device session is required here.");
      }
      if (this.boxBackups === null) {
        return this.error(404, "not_found", "The box has published no list yet.");
      }
      const stick = this.boxBackups["stick"] as { state: string } | null;
      if (path === "/box/backups" && method === "GET") {
        return { status: 200, body: this.boxBackups };
      }
      if (path === "/box/backups/now" && method === "POST") {
        if (this.boxBackups["recipient"] === null) {
          return this.error(409, "no_backup_key", "This box has no backup key yet.");
        }
        if (stick === null || this.boxBackups["known"] !== true) {
          return this.error(409, "no_stick", "No stick that this box uses is plugged in.");
        }
        this.backupNows += 1;
        return { status: 202, body: null };
      }
      if (path === "/box/backups/stick" && method === "POST") {
        const action = (body as { action: string }).action;
        this.stickActions.push(action);
        if (action === "use") {
          if (stick === null) {
            return this.error(409, "no_stick", "No stick is plugged in.");
          }
          if (stick.state !== "new") {
            return this.error(409, "stick_refused", "The stick is not one to adopt.");
          }
          this.boxBackups = {
            ...this.boxBackups,
            known: true,
            stick: { ...stick, state: "adopted" },
          };
        } else {
          this.boxBackups = {
            ...this.boxBackups,
            known: false,
            stick: stick === null ? null : { ...stick, state: "foreign" },
          };
        }
        return { status: 200, body: this.boxBackups };
      }
    }
    if (path === "/box/factory-reset" && method === "POST") {
      if (device?.role !== "admin") {
        return this.error(401, "session_required", "A device session is required here.");
      }
      if ((body as { confirm?: string }).confirm !== "factory reset") {
        return this.error(400, "invalid_body", "confirm must be the two words.", {
          pointer: "/confirm",
        });
      }
      if (!(this.status()["presence"] as { open: boolean }).open) {
        return this.error(
          403,
          "presence_required",
          "Press the box's button and try again within ten minutes.",
        );
      }
      this.factoryResetFlag = true;
      this.auditKinds.push("factory_reset");
      return { status: 202, body: null };
    }
    // What a pairing would do to the box's association id (P5-15): nothing changes.
    if (path === "/peers/pair/preview" && method === "POST") {
      if (device?.role !== "admin") {
        return this.error(403, "admin_role_required", "An admin session is required here.");
      }
      const target = this.pairTarget;
      if (target === null || target.origin !== (body as { url: string }).url) {
        return this.error(502, "peer_unreachable", "The peer did not answer.");
      }
      return {
        status: 200,
        body: {
          hubId: target.hubId,
          name: target.name,
          role: target.role,
          ours: this.associationId,
          theirs: target.associationId,
          adoptable: this.holdsNoJournal(),
          alreadyPaired: this.peerRows.some((row) => row["hubId"] === target.hubId),
        },
      };
    }
    if (path === "/peers/pair" && method === "POST") {
      const request = body as { url: string; code: string };
      const target = this.pairTarget;
      if (target === null || target.origin !== request.url) {
        return this.error(502, "peer_unreachable", "The peer did not answer.");
      }
      // The association id travels with the pairing (P5-15): a box without a journal takes the
      // peer's before the code is spent, a box with one keeps its own and refuses.
      let associationAdopted = false;
      if (target.associationId !== this.associationId) {
        if (!this.holdsNoJournal()) {
          return this.error(
            409,
            "association_mismatch",
            "The peer serves another association than this box, and this box holds a journal: it keeps its own.",
            {
              reason: "box_not_empty",
              ours: this.associationId,
              theirs: target.associationId,
              adoptable: false,
            },
          );
        }
        this.associationId = target.associationId;
        this.invitations.clear();
        this.auditKinds.push("association_adopted");
        this.dropStreams();
        associationAdopted = true;
      }
      if (!target.pairingCodes.has(request.code)) {
        return this.error(403, "bad_code", "The peer refused the code.");
      }
      const mintedFor = target.pairingCodeNames.get(request.code);
      if (mintedFor !== undefined && mintedFor !== this.name) {
        // The code is kept for the box it was minted for (P4-18).
        return this.error(403, "name_mismatch", "The peer minted the code for another box name.");
      }
      target.pairingCodes.delete(request.code);
      const peer = {
        id: this.mintId(),
        url: target.origin,
        hubId: target.hubId,
        name: target.name,
        role: target.role,
        publicKey: { kty: "EC", crv: "P-256", x: "x".repeat(43), y: "y".repeat(43) },
        pairedAt: new Date(this.now()).toISOString(),
        lastAttempt: null,
        lastSuccessAt: null,
        syncing: false,
        updatedAt: new Date(this.now()).toISOString(),
      };
      this.peerRows.push(peer);
      this.peers.push({
        url: target.origin,
        role: target.role,
        name: target.name,
        hubId: target.hubId,
      });
      this.publish("peer", peer);
      // Right after pairing the box pushes the association's own data, and applies the answer.
      this.associationData = target.pushAssociation(this.associationData);
      return { status: 201, body: { ...peer, associationAdopted } };
    }
    return this.error(404, "not_found", `no route ${method} ${path}`);
  }
}

// Whether two versions read the same, `updatedAt` aside (the hub's "known" for a client's push).
function sameContent(a: { updatedAt: string }, b: { updatedAt: string }): boolean {
  const strip = (value: { updatedAt: string }) => {
    const copy: Record<string, unknown> = { ...value };
    delete copy["updatedAt"];
    return canonicalJson(copy);
  };
  return strip(a) === strip(b);
}

// The configuration without its write-only fields (the token).
function readable(config: Record<string, unknown>): Record<string, unknown> {
  const copy = JSON.parse(JSON.stringify(config)) as Record<string, unknown>;
  delete copy["staffPassword"];
  delete copy["adminPassword"];
  const certificate = copy["certificate"] as Record<string, unknown> | undefined;
  if (certificate !== undefined) {
    delete certificate["token"];
  }
  return copy;
}

async function verify(jwk: JsonWebKey, message: string, signature: string): Promise<boolean> {
  try {
    const key = await crypto.subtle.importKey(
      "jwk",
      { ...jwk, ext: true },
      { name: "ECDSA", namedCurve: "P-256" },
      true,
      ["verify"],
    );
    const padded =
      signature.replace(/-/g, "+").replace(/_/g, "/") +
      "=".repeat((4 - (signature.length % 4)) % 4);
    const binary = atob(padded);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) {
      bytes[i] = binary.charCodeAt(i);
    }
    return await crypto.subtle.verify(
      { name: "ECDSA", hash: "SHA-256" },
      key,
      bytes,
      new TextEncoder().encode(message),
    );
  } catch {
    return false;
  }
}

// The browser: its cookie jar per origin, and the fetch the client gets.
export class FakeBrowser {
  readonly jars = new Map<string, string>();
  readonly hubs: FakeHub[];
  // Every stream url opened, in order.
  readonly openedStreams: string[] = [];

  constructor(hubs: FakeHub[]) {
    this.hubs = hubs;
  }

  hub(origin: string): FakeHub | undefined {
    return this.hubs.find((hub) => hub.origin === origin);
  }

  fetch(): FetchLike {
    return async (input, init) => {
      const url = new URL(input);
      const hub = this.hub(url.origin);
      if (hub === undefined || !hub.reachable) {
        throw new TypeError("Failed to fetch");
      }
      const method = init.method ?? "GET";
      if (hub.redirectTo !== null) {
        // Followed, the redirect leads to another origin, which the page's connect-src refuses;
        // not followed, it is an opaque redirect (P5-35).
        if (init.redirect !== "manual") {
          throw new TypeError("Failed to fetch");
        }
        const moved = new Response(null, { status: 200 });
        Object.defineProperty(moved, "type", { value: "opaqueredirect" });
        Object.defineProperty(moved, "status", { value: 0 });
        Object.defineProperty(moved, "ok", { value: false });
        return moved;
      }
      const body = typeof init.body === "string" ? (JSON.parse(init.body) as unknown) : undefined;
      const cookie = init.credentials === "include" ? (this.jars.get(hub.origin) ?? null) : null;
      const answer = await hub.handle(method, url, body, cookie);
      if (hub.loseAnswers.has(`${method} ${url.pathname}`)) {
        throw new TypeError("Failed to fetch");
      }
      if (answer.setCookie !== undefined) {
        this.jars.set(hub.origin, answer.setCookie);
      }
      // Every answer carries the hub's Date header (whole seconds, as HTTP has it): the board's
      // clock and the clock follower (P4-15) read the hub's time off it.
      const date = new Date(hub.now()).toUTCString();
      if (answer.status === 204) {
        return new Response(null, { status: 204, headers: { Date: date } });
      }
      return new Response(JSON.stringify(answer.body), {
        status: answer.status,
        headers: { "Content-Type": "application/json", Date: date },
      });
    };
  }

  // The EventSource factory: a stream on the hub of the url, with the jar's session.
  openStream(): (url: string) => StreamLike {
    return (url) => {
      this.openedStreams.push(url);
      const parsed = new URL(url);
      const hub = this.hub(parsed.origin);
      const source = new FakeEventSource(url);
      if (hub === undefined || !hub.reachable) {
        queueMicrotask(() => source.fail());
        return source;
      }
      const cookie = this.jars.get(hub.origin);
      if (cookie === undefined || !hub.sessions.has(cookie)) {
        queueMicrotask(() => source.fail());
        return source;
      }
      hub.streams.add(source);
      source.hub = hub;
      // Replay after lastEventId, then the opening heartbeat with the newest event's id, as the
      // hub does since P5-29 (hub EventsRoute; contract/sync-protocol.md, "Live events").
      const after = Number(parsed.searchParams.get("lastEventId") ?? "0");
      queueMicrotask(() => {
        for (const event of hub.events) {
          if (event.seq > after) {
            source.deliver(event.seq, event.event, event.data);
          }
        }
        source.deliver(hub.eventSeq, "heartbeat", { at: new Date(hub.now()).toISOString() });
      });
      return source;
    };
  }
}

export class FakeEventSource implements StreamLike {
  readonly url: string;
  hub: FakeHub | null = null;
  closed = false;
  onerror: ((event: Event) => void) | null = null;
  private readonly listeners = new Map<string, ((event: MessageEvent<string>) => void)[]>();

  constructor(url: string) {
    this.url = url;
  }

  addEventListener(type: string, listener: (event: MessageEvent<string>) => void): void {
    const list = this.listeners.get(type) ?? [];
    list.push(listener);
    this.listeners.set(type, list);
  }

  close(): void {
    this.closed = true;
    this.hub?.streams.delete(this);
  }

  deliver(seq: number, type: string, data: unknown): void {
    if (this.closed) {
      return;
    }
    const event = new MessageEvent<string>(type, {
      data: JSON.stringify(data),
      lastEventId: String(seq),
    });
    for (const listener of this.listeners.get(type) ?? []) {
      listener(event);
    }
  }

  fail(): void {
    if (this.closed) {
      return;
    }
    this.hub?.streams.delete(this);
    this.onerror?.(new Event("error"));
  }
}
